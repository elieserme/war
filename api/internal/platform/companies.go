package platform

import (
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/billing"
	"decisao/internal/core"
)

// The companies of the SaaS, for the operators (10 §4.2): the list with search, one company
// with its members, and the block (10 §3.2). A blocked company has the status suspended:
// nobody enters it (the access of its memberships is inactive, its tokens are no longer
// issued) and its sessions end; unblocking gives it back as it was.

type companyRow struct {
	ID, TradeName, LegalName, Status string
	Email                            *string
	CreatedAt, LastAccessAt          *time.Time
	BlockedAt                        *time.Time
	BlockedReason                    *string
	Members                          int64
	Owners                           *string
	Plan, Subscription               *string
	TrialEndsAt                      *time.Time
	PartnerID                        *uuid.UUID
	PartnerName                      *string
	PartnerSince                     *time.Time
}

const companyColumns = `c.id, c.trade_name, c.legal_name, c.status, c.email, c.created_at, c.last_access_at, c.blocked_at,
	c.blocked_reason,
	(select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
	(select string_agg(u.email, ', ' order by u.email) from user_company uc join custom_user u on u.id = uc.user_id
		where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles)),
	p.name, s.status, s.trial_ends_at, pp.id, pp.name, s.partner_since`

// companyFrom joins the subscription and its plan, aliased s and p
const companyFrom = " from company c left join subscription s on s.company_id = c.id left join plan p on p.id = s.plan_id " +
	"left join platform_partner pp on pp.id = s.partner_id "

func scanCompany(row interface{ Scan(...any) error }) (*companyRow, error) {
	var r companyRow
	err := row.Scan(&r.ID, &r.TradeName, &r.LegalName, &r.Status, &r.Email, &r.CreatedAt, &r.LastAccessAt,
		&r.BlockedAt, &r.BlockedReason, &r.Members, &r.Owners, &r.Plan, &r.Subscription, &r.TrialEndsAt,
		&r.PartnerID, &r.PartnerName, &r.PartnerSince)
	return &r, err
}

func (r *companyRow) view() *core.Object {
	return core.Obj("id", r.ID, "cnpj", r.ID, "tradeName", r.TradeName, "legalName", r.LegalName, "status", r.Status,
		"email", r.Email, "createdAt", core.InstantPtr(r.CreatedAt), "lastAccessAt", core.InstantPtr(r.LastAccessAt), "blockedAt", core.InstantPtr(r.BlockedAt),
		"blockedReason", r.BlockedReason, "members", r.Members, "owners", r.Owners, "plan", r.Plan,
		"subscriptionStatus", r.Subscription, "trialEndsAt", core.InstantPtr(r.TrialEndsAt), "partner", r.partner())
}

// partner is the partner of the company's subscription, {id, name, since}, or nil
func (r *companyRow) partner() any {
	if r.PartnerID == nil {
		return nil
	}
	return core.Obj("id", *r.PartnerID, "name", r.PartnerName, "since", core.InstantPtr(r.PartnerSince))
}

// companies is GET /v1/platform/companies?q=&status=&subscription=: the newest first
func (h *handlers) companies(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	q, _ := origin.Param("q")
	status, _ := origin.Param("status")
	where := `($1 = '' or c.trade_name ilike $2 or c.legal_name ilike $2 or c.id ilike $2 or c.email ilike $2)
		and ($3 = '' or c.status = $3) and ($4 = '' or s.status = $4) and ($5 = '' or s.partner_id::text = $5)`
	subscription, _ := origin.Param("subscription")
	partner, _ := origin.Param("partnerId")
	args := []any{q, like(q), status, subscription, partner}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*)"+companyFrom+"where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+companyColumns+companyFrom+"where "+where+
			" order by c.created_at desc nulls last, c.id limit $6 offset $7", append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			r, err := scanCompany(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, r.view())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// company is GET /v1/platform/companies/{id}: with its members and its count of stores
func (h *handlers) company(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	id := c.Params("id")
	var view *core.Object
	if err := h.read(ctx, func(db core.Querier) error {
		r, err := scanCompany(db.QueryRow(ctx, "select "+companyColumns+companyFrom+"where c.id = $1", id))
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		view = r.view()
		var stores int64
		if err := db.QueryRow(ctx, "select count(*) from store where tenant_id = $1", id).Scan(&stores); err != nil {
			return core.DBErr(err)
		}
		view.Set("stores", stores)
		subscription, err := billing.Load(ctx, db, id, false)
		if err != nil {
			return err
		}
		if subscription != nil {
			view.Set("subscription", subscription.View())
		} else {
			view.Set("subscription", nil)
		}
		// The last invoices
		invoices := []any{}
		invoiceRows, err := db.Query(ctx, "select "+billing.InvoiceColumns+" from invoice i where i.company_id = $1 and i.status <> 'void' order by i.period_start desc, i.number desc limit 12", id)
		if err != nil {
			return core.DBErr(err)
		}
		for invoiceRows.Next() {
			inv, err := billing.ScanInvoice(invoiceRows)
			if err != nil {
				invoiceRows.Close()
				return core.DBErr(err)
			}
			invoices = append(invoices, inv.View())
		}
		invoiceRows.Close()
		if err := invoiceRows.Err(); err != nil {
			return core.DBErr(err)
		}
		view.Set("invoices", invoices)
		rows, err := db.Query(ctx, `select u.id, u.name, u.email, uc.status, uc.roles, u.blocked_at, u.last_login_at
			from user_company uc join custom_user u on u.id = uc.user_id where uc.company_id = $1
			order by 'owner' <> all(uc.roles), u.name`, id)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		members := []any{}
		for rows.Next() {
			var user uuid.UUID
			var name, email, status string
			var roles []string
			var blocked, login *time.Time
			if err := rows.Scan(&user, &name, &email, &status, &roles, &blocked, &login); err != nil {
				return core.DBErr(err)
			}
			if roles == nil {
				roles = []string{}
			}
			members = append(members, core.Obj("userId", user, "name", name, "email", email, "status", status,
				"roles", roles, "blockedAt", core.InstantPtr(blocked), "lastLoginAt", core.InstantPtr(login)))
		}
		view.Set("users", members)
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, view)
}

// blockCompany is POST /v1/platform/companies/{id}/block with the reason
func (h *handlers) blockCompany(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	reason, err := readReason(c)
	if err != nil {
		return err
	}
	return h.setCompany(c, caller, c.Params("id"), true, reason)
}

// unblockCompany is POST /v1/platform/companies/{id}/unblock
func (h *handlers) unblockCompany(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.setCompany(c, caller, c.Params("id"), false, nil)
}

func (h *handlers) setCompany(c fiber.Ctx, caller *core.PlatformCaller, id string, block bool, reason *string) error {
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var status string
	err = tx.Row("select status from company where id = $1 for update", id).Scan(&status)
	if core.IsNoRows(err) {
		return core.NotFound()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if status == "cancelled" {
		return core.Conflict("company_cancelled", "A empresa foi cancelada.")
	}
	if block {
		if err := tx.X("update company set status = 'suspended', blocked_at = $1, blocked_reason = $2 where id = $3",
			tx.Now, reason, id); err != nil {
			return err
		}
		if err := tx.X("update refresh_token set revoked_at = $1 where company_id = $2 and revoked_at is null", tx.Now, id); err != nil {
			return err
		}
	} else if err := tx.X("update company set status = 'active', blocked_at = null, blocked_reason = null where id = $1", id); err != nil {
		return err
	}
	action, data := "company.unblocked", map[string]any{}
	if block {
		action, data = "company.blocked", map[string]any{"reason": *reason}
	}
	if err := core.PlatformAudit(tx, caller, action, "company", id, data); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return h.company(c)
}
