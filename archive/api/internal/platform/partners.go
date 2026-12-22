package platform

import (
	"context"
	"crypto/rand"
	"fmt"
	"math/big"
	"regexp"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/billing"
	"decisao/internal/core"
)

// The partners of the platform (10 §3.5, phase P5): consultants, accountants and others who
// bring companies, by their referral code at the signup or linked by an operator, and earn a
// share of the invoices those companies pay (billing.commission). An operator keeps them, links
// companies and records the payouts; a partner's account (role partner) sees, in the portal,
// only its own companies, commissions and payouts.

const partnerColumns = `p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code, p.commission_percent,
	p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
	(select count(*) from subscription s where s.partner_id = p.id),
	coalesce((select sum(amount) from partner_commission c where c.partner_id = p.id and c.payout_id is null), 0),
	coalesce((select sum(amount) from partner_commission c where c.partner_id = p.id), 0)`

func scanPartner(row pgx.Row) (*core.Object, error) {
	var id uuid.UUID
	var kind, name, code, status string
	var document, email, phone, pix, notes *string
	var percent, balance, earned decimal.Decimal
	var months *int32
	var created time.Time
	var companies int64
	if err := row.Scan(&id, &kind, &name, &document, &email, &phone, &code, &percent, &months, &pix, &status, &notes,
		&created, &companies, &balance, &earned); err != nil {
		return nil, err
	}
	return core.Obj("id", id, "kind", kind, "name", name, "document", document, "email", email, "phone", phone,
		"referralCode", code, "commissionPercent", core.Scaled(percent, 2), "commissionMonths", months, "pixKey", pix,
		"status", status, "notes", notes, "createdAt", core.Instant(created), "companies", companies,
		"balance", core.Scaled(balance, 2), "earned", core.Scaled(earned, 2)), nil
}

func partnerView(ctx context.Context, q core.Querier, id uuid.UUID) (*core.Object, error) {
	view, err := scanPartner(q.QueryRow(ctx, "select "+partnerColumns+" from platform_partner p where p.id = $1", id))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return view, nil
}

// partnerOf is the partner of the caller when it is a partner's account (the portal)
func (h *handlers) partnerOf(c fiber.Ctx) (uuid.UUID, error) {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return uuid.Nil, err
	}
	if caller.Role != core.PlatformPartner || caller.PartnerID == nil {
		return uuid.Nil, core.Forbidden("forbidden", "Só para parceiros da plataforma.")
	}
	return *caller.PartnerID, nil
}

// partners is GET /v1/platform/partners?q=&status=: by name
func (h *handlers) partners(c fiber.Ctx) error {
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
	where := ` where ($1 = '' or p.name ilike $2 or p.referral_code ilike $2 or p.email ilike $2 or p.document ilike $2)
		and ($3 = '' or p.status = $3)`
	args := []any{q, like(q), status}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from platform_partner p"+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+partnerColumns+" from platform_partner p"+where+" order by p.name, p.id limit $4 offset $5",
			append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			view, err := scanPartner(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, view)
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// partner is GET /v1/platform/partners/{id}: with its accounts
func (h *handlers) partner(c fiber.Ctx) error {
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
		if view, err = partnerView(ctx, db, id); err != nil {
			return err
		}
		rows, err := db.Query(ctx, "select "+accountColumns+" from platform_account where partner_id = $1 order by name", id)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		accounts := []any{}
		for rows.Next() {
			a, err := scanAccount(rows)
			if err != nil {
				return core.DBErr(err)
			}
			accounts = append(accounts, accountView(a))
		}
		view.Set("accounts", accounts)
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, view)
}

type partnerRequest struct {
	Kind              *string          `json:"kind"`
	Name              *string          `json:"name"`
	Document          *string          `json:"document"`
	Email             *string          `json:"email"`
	Phone             *string          `json:"phone"`
	ReferralCode      *string          `json:"referralCode"`
	CommissionPercent *decimal.Decimal `json:"commissionPercent"`
	CommissionMonths  *int32           `json:"commissionMonths"`
	PixKey            *string          `json:"pixKey"`
	Status            *string          `json:"status"`
	Notes             *string          `json:"notes"`
}

var unaccented = strings.NewReplacer("á", "a", "à", "a", "â", "a", "ã", "a", "é", "e", "ê", "e", "í", "i", "ó", "o",
	"ô", "o", "õ", "o", "ú", "u", "ü", "u", "ç", "c", "Á", "A", "À", "A", "Â", "A", "Ã", "A", "É", "E", "Ê", "E", "Í", "I",
	"Ó", "O", "Ô", "O", "Õ", "O", "Ú", "U", "Ü", "U", "Ç", "C")

var referralPattern = regexp.MustCompile(`^[A-Z0-9-]{3,30}$`)

func digitsOnly(s string) string {
	return strings.Map(func(r rune) rune {
		if r >= '0' && r <= '9' {
			return r
		}
		return -1
	}, s)
}

func blankNil(p *string) *string {
	if p == nil || strings.TrimSpace(*p) == "" {
		return nil
	}
	v := strings.TrimSpace(*p)
	return &v
}

func readPartner(c fiber.Ctx) (*partnerRequest, error) {
	var r partnerRequest
	if err := readJSON(c, &r); err != nil {
		return nil, err
	}
	var e core.Errors
	if r.Kind == nil {
		r.Kind = ptr("other")
	}
	if r.Status == nil {
		r.Status = ptr("active")
	}
	core.Check(&e, "kind", text(r.Kind), []core.Rule{core.Pattern("consultant|accountant|other")})
	core.Check(&e, "status", text(r.Status), []core.Rule{core.Pattern("active|inactive")})
	core.Check(&e, "name", text(r.Name), []core.Rule{core.NotBlank, core.Max(255)})
	core.Check(&e, "email", text(blankNil(r.Email)), []core.Rule{core.Email, core.Max(255)})
	core.Check(&e, "pixKey", text(r.PixKey), []core.Rule{core.Max(255)})
	core.Check(&e, "notes", text(r.Notes), []core.Rule{core.Max(2000)})
	if r.Document = blankNil(r.Document); r.Document != nil {
		d := strings.ToUpper(strings.NewReplacer(".", "", "-", "", "/", "", " ", "").Replace(*r.Document))
		if !(len(d) == 11 && core.IsValidCPF(d)) && !(len(d) == 14 && core.IsValidCNPJ(d)) {
			e.Add("document", "CPF ou CNPJ inválido.")
		}
		r.Document = &d
	}
	if r.Phone = blankNil(r.Phone); r.Phone != nil {
		d := digitsOnly(*r.Phone)
		if len(d) < 10 || len(d) > 13 {
			e.Add("phone", "Telefone com DDD.")
		}
		r.Phone = &d
	}
	if r.ReferralCode = blankNil(r.ReferralCode); r.ReferralCode != nil {
		code := billing.NormalizeReferral(*r.ReferralCode)
		if !referralPattern.MatchString(code) {
			e.Add("referralCode", "De 3 a 30 letras, números ou hífens.")
		}
		r.ReferralCode = &code
	}
	switch p := r.CommissionPercent; {
	case p == nil:
		r.CommissionPercent = ptr(decimal.Zero)
	case p.IsNegative() || p.GreaterThan(decimal.NewFromInt(100)):
		e.Add("commissionPercent", "De 0 a 100.")
	case !p.Equal(p.Round(2)):
		e.Add("commissionPercent", "no máximo 2 casas decimais")
	}
	if m := r.CommissionMonths; m != nil && (*m < 1 || *m > 120) {
		e.Add("commissionMonths", "De 1 a 120 meses, ou vazio (sempre).")
	}
	if err := e.Check(); err != nil {
		return nil, err
	}
	r.Email = blankNil(r.Email)
	if r.Email != nil {
		r.Email = ptr(core.NormalizeEmail(*r.Email))
	}
	r.PixKey, r.Notes = blankNil(r.PixKey), blankNil(r.Notes)
	*r.Name = strings.TrimSpace(*r.Name)
	return &r, nil
}

// newReferral is a free code from the name: its first word, up to 12 letters, and 4 digits
func newReferral(tx *core.Tx, name string) (string, error) {
	word := ""
	for _, r := range strings.ToUpper(unaccented.Replace(strings.Fields(name + " PARCEIRO")[0])) {
		if (r >= 'A' && r <= 'Z') || (r >= '0' && r <= '9') {
			word += string(r)
		}
	}
	if len(word) > 12 {
		word = word[:12]
	}
	if word == "" {
		word = "PARCEIRO"
	}
	for range 20 {
		n, err := rand.Int(rand.Reader, big.NewInt(10_000))
		if err != nil {
			return "", err
		}
		code := fmt.Sprintf("%s-%04d", word, n.Int64())
		var taken bool
		if err := tx.Row("select exists (select 1 from platform_partner where referral_code = $1)", code).Scan(&taken); err != nil {
			return "", core.DBErr(err)
		}
		if !taken {
			return code, nil
		}
	}
	return "", core.Conflict("referral_code_taken", "Não foi possível gerar um código livre: informe um.")
}

func referralTaken(tx *core.Tx, code string, id uuid.UUID) error {
	var taken bool
	if err := tx.Row("select exists (select 1 from platform_partner where referral_code = $1 and id <> $2)", code, id).Scan(&taken); err != nil {
		return core.DBErr(err)
	}
	if taken {
		return core.Conflict("referral_code_taken", "Código de indicação já usado por outro parceiro.")
	}
	return nil
}

func (r *partnerRequest) audit() map[string]any {
	return map[string]any{"name": *r.Name, "kind": *r.Kind, "status": *r.Status, "referralCode": *r.ReferralCode,
		"commissionPercent": core.Scaled(*r.CommissionPercent, 2), "commissionMonths": r.CommissionMonths}
}

// createPartner is POST /v1/platform/partners; without referralCode, one is made from the name
func (h *handlers) createPartner(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	r, err := readPartner(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	id := core.NewID()
	if r.ReferralCode == nil {
		code, err := newReferral(tx, *r.Name)
		if err != nil {
			return err
		}
		r.ReferralCode = &code
	} else if err := referralTaken(tx, *r.ReferralCode, id); err != nil {
		return err
	}
	if err := tx.X(`insert into platform_partner (id, kind, name, document, email, phone, referral_code, commission_percent,
		commission_months, pix_key, status, notes, created_at, created_by) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10,
		$11, $12, $13, $14)`, id, *r.Kind, *r.Name, r.Document, r.Email, r.Phone, *r.ReferralCode, *r.CommissionPercent,
		r.CommissionMonths, r.PixKey, *r.Status, r.Notes, tx.Now, caller.AccountID); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "partner.created", "partner", id.String(), r.audit()); err != nil {
		return err
	}
	view, err := partnerView(tx.Ctx(), tx, id)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.Created(c, view, "/v1/platform/partners/"+id.String())
}

// updatePartner is PUT /v1/platform/partners/{id}: a new percent or term counts from the next
// paid invoice; what was earned stays
func (h *handlers) updatePartner(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	r, err := readPartner(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var code string
	if err := tx.Row("select referral_code from platform_partner where id = $1 for update", id).Scan(&code); core.IsNoRows(err) {
		return core.NotFound()
	} else if err != nil {
		return core.DBErr(err)
	}
	if r.ReferralCode == nil {
		r.ReferralCode = &code
	} else if err := referralTaken(tx, *r.ReferralCode, id); err != nil {
		return err
	}
	if err := tx.X(`update platform_partner set kind = $2, name = $3, document = $4, email = $5, phone = $6, referral_code = $7,
		commission_percent = $8, commission_months = $9, pix_key = $10, status = $11, notes = $12, updated_at = $13 where id = $1`,
		id, *r.Kind, *r.Name, r.Document, r.Email, r.Phone, *r.ReferralCode, *r.CommissionPercent, r.CommissionMonths,
		r.PixKey, *r.Status, r.Notes, tx.Now); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "partner.updated", "partner", id.String(), r.audit()); err != nil {
		return err
	}
	view, err := partnerView(tx.Ctx(), tx, id)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, view)
}

// The lists of a partner, for the operator (/partners/{id}/...) and the portal (/partner/...)

func (h *handlers) partnerCompanies(c fiber.Ctx, partner uuid.UUID) error {
	ctx := c.Context()
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from subscription where partner_id = $1", partner).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, `select c.id, c.trade_name, c.status, p.name, s.status, s.partner_since, c.created_at,
				coalesce((select sum(amount) from partner_commission pc where pc.partner_id = $1 and pc.company_id = c.id), 0)
			from subscription s join company c on c.id = s.company_id join plan p on p.id = s.plan_id
			where s.partner_id = $1 order by s.partner_since desc nulls last, c.id limit $2 offset $3`, partner, size, page*size)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id, name, status, plan, subscription string
			var since, created *time.Time
			var earned decimal.Decimal
			if err := rows.Scan(&id, &name, &status, &plan, &subscription, &since, &created, &earned); err != nil {
				return core.DBErr(err)
			}
			items = append(items, core.Obj("id", id, "cnpj", id, "tradeName", name, "status", status, "plan", plan,
				"subscriptionStatus", subscription, "partnerSince", core.InstantPtr(since), "createdAt", core.InstantPtr(created),
				"earned", core.Scaled(earned, 2)))
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

func (h *handlers) partnerCommissions(c fiber.Ctx, partner uuid.UUID) error {
	ctx := c.Context()
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	unpaid, _ := origin.Param("unpaid")
	where := " where c.partner_id = $1 and ($2 <> 'true' or c.payout_id is null)"
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from partner_commission c"+where, partner, unpaid).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, `select c.id, c.company_id, c.company_name, c.invoice_id, i.number, i.period_start, c.base,
				c.percent, c.amount, c.payout_id, c.created_at
			from partner_commission c join invoice i on i.id = c.invoice_id`+where+
			" order by c.created_at desc, c.id limit $3 offset $4", partner, unpaid, size, page*size)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var id, invoice uuid.UUID
			var company, name string
			var number int64
			var period, created time.Time
			var base, percent, amount decimal.Decimal
			var payout *uuid.UUID
			if err := rows.Scan(&id, &company, &name, &invoice, &number, &period, &base, &percent, &amount, &payout, &created); err != nil {
				return core.DBErr(err)
			}
			items = append(items, core.Obj("id", id, "companyId", company, "companyName", name, "invoiceId", invoice,
				"invoiceNumber", number, "periodStart", core.Instant(period), "base", core.Scaled(base, 2),
				"percent", core.Scaled(percent, 2), "amount", core.Scaled(amount, 2), "payoutId", payout,
				"createdAt", core.Instant(created)))
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

const payoutColumns = `o.id, o.amount, o.paid_at, o.method, o.reference, o.created_at,
	(select count(*) from partner_commission c where c.payout_id = o.id), (select a.name from platform_account a where a.id = o.account_id)`

func scanPayout(row pgx.Row) (*core.Object, error) {
	var id uuid.UUID
	var amount decimal.Decimal
	var paid time.Time
	var method string
	var reference, account *string
	var created time.Time
	var commissions int64
	if err := row.Scan(&id, &amount, &paid, &method, &reference, &created, &commissions, &account); err != nil {
		return nil, err
	}
	return core.Obj("id", id, "amount", core.Scaled(amount, 2), "paidAt", core.Date{Time: paid}, "method", method,
		"reference", reference, "createdAt", core.Instant(created), "commissions", commissions, "accountName", account), nil
}

func (h *handlers) partnerPayouts(c fiber.Ctx, partner uuid.UUID) error {
	ctx := c.Context()
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from partner_payout where partner_id = $1", partner).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+payoutColumns+" from partner_payout o where o.partner_id = $1 order by o.paid_at desc, o.created_at desc limit $2 offset $3",
			partner, size, page*size)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			view, err := scanPayout(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, view)
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// byPartner runs a list of the partner of the path, for an operator
func (h *handlers) byPartner(list func(*handlers, fiber.Ctx, uuid.UUID) error) fiber.Handler {
	return func(c fiber.Ctx) error {
		if _, err := h.operator(c); err != nil {
			return err
		}
		id, err := core.PathID(c, "id")
		if err != nil {
			return err
		}
		var found bool
		if err := h.read(c.Context(), func(db core.Querier) error {
			return core.DBErr(db.QueryRow(c.Context(), "select exists (select 1 from platform_partner where id = $1)", id).Scan(&found))
		}); err != nil {
			return err
		}
		if !found {
			return core.NotFound()
		}
		return list(h, c, id)
	}
}

// ofCaller runs a list of the caller's own partner (the portal)
func (h *handlers) ofCaller(list func(*handlers, fiber.Ctx, uuid.UUID) error) fiber.Handler {
	return func(c fiber.Ctx) error {
		partner, err := h.partnerOf(c)
		if err != nil {
			return err
		}
		return list(h, c, partner)
	}
}

// me is GET /v1/platform/partner: the caller's partner, without the operator's notes
func (h *handlers) partnerMe(c fiber.Ctx) error {
	partner, err := h.partnerOf(c)
	if err != nil {
		return err
	}
	var view *core.Object
	if err := h.read(c.Context(), func(db core.Querier) error {
		view, err = partnerView(c.Context(), db, partner)
		return err
	}); err != nil {
		return err
	}
	// The operator's notes are not the partner's
	view.Set("notes", nil)
	return core.OK(c, view)
}

type payoutRequest struct {
	PaidAt    *string `json:"paidAt"`
	Method    *string `json:"method"`
	Reference *string `json:"reference"`
}

// createPayout is POST /v1/platform/partners/{id}/payouts: the payment made outside (Pix,
// transfer) of the whole balance; the commissions without a payout are settled by it
func (h *handlers) createPayout(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	var r payoutRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "method", text(r.Method), []core.Rule{core.NotBlank, core.Max(30)})
	core.Check(&e, "reference", text(r.Reference), []core.Rule{core.Max(255)})
	paid := core.Today()
	if r.PaidAt != nil && *r.PaidAt != "" {
		if t, ok := core.ParseDate(*r.PaidAt); !ok {
			e.Add("paidAt", "Data inválida.")
		} else if t.After(core.Today()) {
			e.Add("paidAt", "Não pode ser no futuro.")
		} else {
			paid = t
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var found bool
	if err := tx.Row("select true from platform_partner where id = $1 for update", id).Scan(&found); core.IsNoRows(err) {
		return core.NotFound()
	} else if err != nil {
		return core.DBErr(err)
	}
	var balance decimal.Decimal
	if err := tx.Row("select coalesce(sum(amount), 0) from partner_commission where partner_id = $1 and payout_id is null", id).Scan(&balance); err != nil {
		return core.DBErr(err)
	}
	if !balance.IsPositive() {
		return core.Conflict("nothing_to_pay", "O parceiro não tem saldo de comissões a pagar.")
	}
	payout := core.NewID()
	if err := tx.X(`insert into partner_payout (id, partner_id, amount, paid_at, method, reference, account_id, created_at)
		values ($1, $2, $3, $4, $5, $6, $7, $8)`, payout, id, balance, paid, strings.TrimSpace(*r.Method), blankNil(r.Reference),
		caller.AccountID, tx.Now); err != nil {
		return err
	}
	if err := tx.X("update partner_commission set payout_id = $2 where partner_id = $1 and payout_id is null", id, payout); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "partner.payout", "partner", id.String(),
		map[string]any{"payoutId": payout, "amount": core.Scaled(balance, 2), "method": strings.TrimSpace(*r.Method)}); err != nil {
		return err
	}
	view, err := scanPayout(tx.Row("select "+payoutColumns+" from partner_payout o where o.id = $1", payout))
	if err != nil {
		return core.DBErr(err)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.Created(c, view, "/v1/platform/partners/"+id.String()+"/payouts")
}

type companyPartnerRequest struct {
	PartnerID *string `json:"partnerId"`
}

// setCompanyPartner is PUT /v1/platform/companies/{id}/partner: { partnerId } links the company
// to an active partner (from now: commission_months counts from here), null takes it off
func (h *handlers) setCompanyPartner(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	company := c.Params("id")
	var r companyPartnerRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	var partner *uuid.UUID
	if r.PartnerID != nil && *r.PartnerID != "" {
		id, ok := core.ParseUUID(*r.PartnerID)
		if !ok {
			return core.Invalid("partnerId", "Parceiro inválido.")
		}
		partner = &id
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var current *uuid.UUID
	if err := tx.Row("select partner_id from subscription where company_id = $1 for update", company).Scan(&current); core.IsNoRows(err) {
		return core.NotFound()
	} else if err != nil {
		return core.DBErr(err)
	}
	if partner != nil {
		var active bool
		if err := tx.Row("select status = 'active' from platform_partner where id = $1", *partner).Scan(&active); core.IsNoRows(err) || (err == nil && !active) {
			return core.Invalid("partnerId", "Parceiro não encontrado ou inativo.")
		} else if err != nil {
			return core.DBErr(err)
		}
	}
	if (current == nil) != (partner == nil) || (current != nil && *current != *partner) {
		var since any
		if partner != nil {
			since = tx.Now
		}
		if err := tx.X("update subscription set partner_id = $2, partner_since = $3, updated_at = $4 where company_id = $1",
			company, partner, since, tx.Now); err != nil {
			return err
		}
		if err := core.PlatformAudit(tx, caller, "company.partner", "company", company,
			map[string]any{"from": current, "to": partner}); err != nil {
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.NoContent(c)
}
