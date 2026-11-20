package platform

import (
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// The user accounts of every company (custom_user), for the operators (10 §3.2): a blocked
// account enters no company (its access is inactive, signin answers account_blocked) and
// its sessions end; signing it out ends them without blocking it.

type userRow struct {
	ID                     uuid.UUID
	Name, Email            string
	CreatedAt, LastLoginAt *time.Time
	BlockedAt              *time.Time
	BlockedReason          *string
	MFAEnabled             bool
	Companies              int64
}

const userColumns = `u.id, u.name, u.email, u.created_at, u.last_login_at, u.blocked_at, u.blocked_reason,
	u.totp_enabled_at is not null,
	(select count(*) from user_company uc where uc.user_id = u.id)`

func scanUser(row interface{ Scan(...any) error }) (*userRow, error) {
	var r userRow
	err := row.Scan(&r.ID, &r.Name, &r.Email, &r.CreatedAt, &r.LastLoginAt, &r.BlockedAt, &r.BlockedReason, &r.MFAEnabled, &r.Companies)
	return &r, err
}

func (r *userRow) view() *core.Object {
	return core.Obj("id", r.ID, "name", r.Name, "email", r.Email, "createdAt", core.InstantPtr(r.CreatedAt), "lastLoginAt", core.InstantPtr(r.LastLoginAt),
		"blockedAt", core.InstantPtr(r.BlockedAt), "blockedReason", r.BlockedReason, "mfaEnabled", r.MFAEnabled, "companies", r.Companies)
}

// users is GET /v1/platform/users?q=&blocked=true
func (h *handlers) users(c fiber.Ctx) error {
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
	where := "($1 = '' or u.name ilike $2 or u.email ilike $2) and (not $3 or u.blocked_at is not null)"
	args := []any{q, like(q), origin.Flag("blocked")}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from custom_user u where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+userColumns+" from custom_user u where "+where+
			" order by u.created_at desc nulls last, u.id limit $4 offset $5", append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			r, err := scanUser(rows)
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

// user is GET /v1/platform/users/{id}: with its companies and its open sessions
func (h *handlers) user(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	var view *core.Object
	if err := h.read(ctx, func(db core.Querier) error {
		r, err := scanUser(db.QueryRow(ctx, "select "+userColumns+" from custom_user u where u.id = $1", id))
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		if err != nil {
			return core.DBErr(err)
		}
		view = r.view()
		var sessions int64
		if err := db.QueryRow(ctx, `select count(distinct family_id) from refresh_token where user_id = $1
			and revoked_at is null and expires_at > now()`, id).Scan(&sessions); err != nil {
			return core.DBErr(err)
		}
		view.Set("sessions", sessions)
		rows, err := db.Query(ctx, `select c.id, c.trade_name, c.status, uc.status, uc.roles from user_company uc
			join company c on c.id = uc.company_id where uc.user_id = $1 order by c.trade_name`, id)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		companies := []any{}
		for rows.Next() {
			var company, name, companyStatus, status string
			var roles []string
			if err := rows.Scan(&company, &name, &companyStatus, &status, &roles); err != nil {
				return core.DBErr(err)
			}
			if roles == nil {
				roles = []string{}
			}
			companies = append(companies, core.Obj("companyId", company, "tradeName", name, "companyStatus", companyStatus,
				"status", status, "roles", roles))
		}
		view.Set("memberships", companies)
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, view)
}

// blockUser is POST /v1/platform/users/{id}/block with the reason
func (h *handlers) blockUser(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	reason, err := readReason(c)
	if err != nil {
		return err
	}
	return h.setUser(c, caller, "user.blocked", reason)
}

// unblockUser is POST /v1/platform/users/{id}/unblock
func (h *handlers) unblockUser(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.setUser(c, caller, "user.unblocked", nil)
}

// signoutUser is POST /v1/platform/users/{id}/signout: every session of the user ends
func (h *handlers) signoutUser(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	return h.setUser(c, caller, "user.signed_out", nil)
}

func (h *handlers) setUser(c fiber.Ctx, caller *core.PlatformCaller, action string, reason *string) error {
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var found bool
	if err := tx.Row("select exists (select 1 from custom_user where id = $1)", id).Scan(&found); err != nil {
		return core.DBErr(err)
	}
	if !found {
		return core.NotFound()
	}
	data := map[string]any{}
	switch action {
	case "user.blocked":
		data["reason"] = *reason
		err = tx.X("update custom_user set blocked_at = $1, blocked_reason = $2 where id = $3", tx.Now, reason, id)
	case "user.unblocked":
		err = tx.X("update custom_user set blocked_at = null, blocked_reason = null where id = $1", id)
	}
	if err != nil {
		return err
	}
	if action != "user.unblocked" {
		if err := tx.X("update refresh_token set revoked_at = $1 where user_id = $2 and revoked_at is null", tx.Now, id); err != nil {
			return err
		}
	}
	if err := core.PlatformAudit(tx, caller, action, "user", id.String(), data); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return h.user(c)
}

// resetUserMFA is POST /v1/platform/users/{id}/reset-mfa with the reason: the support turns
// off the second factor of a user who lost the phone and the recovery codes (02 §5.6), after
// checking who asks. The sessions end and the user hears of it by e-mail; 409 mfa_disabled
// when it is not on.
func (h *handlers) resetUserMFA(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	reason, err := readReason(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	was, err := core.ResetMFA(tx, id)
	if err != nil {
		return err
	}
	if !was {
		return core.Conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.")
	}
	var name, email string
	if err := tx.Row("select name, email from custom_user where id = $1", id).Scan(&name, &email); err != nil {
		return core.DBErr(err)
	}
	if err := core.Enqueue(tx, "", email, "mfa_disabled", map[string]string{"name": name,
		"by": "o suporte da plataforma", "link": h.app.Settings.WebURL + "/account/security"}); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "user.mfa_reset", "user", id.String(),
		map[string]any{"reason": *reason}); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return h.user(c)
}
