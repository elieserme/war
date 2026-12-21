// Package billing is the subscription of a company to a plan (10 §3.3): the trial started at
// the signup, the limits of the plan (users and stores) checked where they grow, the change
// of plan by the owner, and the routes /v1/billing the company sees. The invoices and the
// payments come in the next phase (10 §3.4).
//
// The plans and the subscriptions are global tables (public.plan, public.subscription,
// without tenant_id): the platform manages them across the companies.
package billing

import (
	"context"
	"fmt"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/fiscal"
)

// Plan is a row of public.plan
type Plan struct {
	ID          uuid.UUID
	Code, Name  string
	Description *string
	Price       decimal.Decimal
	MaxUsers    *int32
	MaxStores   *int32
	Active      bool
	Public      bool
	IsDefault   bool
	SortOrder   int32
	CreatedAt   time.Time
	// The notas a month (11 §11.3); nil: no limit
	MaxFiscalDocuments *int32
}

// PlanColumns are the columns of ScanPlan, of the table aliased p
const PlanColumns = `p.id, p.code, p.name, p.description, p.price, p.max_users, p.max_stores, p.active, p.public,
	p.is_default, p.sort_order, p.created_at, p.max_fiscal_documents`

func ScanPlan(row pgx.Row) (*Plan, error) {
	var p Plan
	err := row.Scan(&p.ID, &p.Code, &p.Name, &p.Description, &p.Price, &p.MaxUsers, &p.MaxStores, &p.Active, &p.Public,
		&p.IsDefault, &p.SortOrder, &p.CreatedAt, &p.MaxFiscalDocuments)
	return &p, err
}

func limit(n *int32) any {
	if n == nil {
		return nil
	}
	return *n
}

// View is the plan as the clients read it
func (p *Plan) View() *core.Object {
	return core.Obj("id", p.ID, "code", p.Code, "name", p.Name, "description", p.Description, "price", core.Scaled(p.Price, 2),
		"maxUsers", limit(p.MaxUsers), "maxStores", limit(p.MaxStores), "maxFiscalDocuments", limit(p.MaxFiscalDocuments),
		"active", p.Active, "public", p.Public,
		"isDefault", p.IsDefault, "sortOrder", p.SortOrder)
}

// Subscription is a row of public.subscription with its plans
type Subscription struct {
	CompanyID   string
	Plan        *Plan
	NextPlan    *Plan
	Status      string
	TrialEndsAt *time.Time
	PeriodStart *time.Time
	PeriodEnd   *time.Time
	LastPaidAt  *time.Time
	// A discount of the operator, in percent, on the invoices of the months that start before
	// DiscountUntil (nil: all)
	DiscountPercent *decimal.Decimal
	DiscountUntil   *time.Time
	Users           int64
	Stores          int64
	// The notas of the month (11 §11.3)
	FiscalDocuments int64
	// The balance of the credits, and the open invoice due first
	Credit    decimal.Decimal
	Open      *Invoice
	CreatedAt time.Time
}

// Load is the subscription of the company with its usage (lock: for update, for a change
// that depends on it), or nil when the company has none (made before the plans existed and
// left without one, or with no plan to start)
func Load(ctx context.Context, q core.Querier, company string, lock bool) (*Subscription, error) {
	sql := `select s.company_id, s.plan_id, s.next_plan_id, s.status, s.trial_ends_at, s.period_start, s.period_end,
		s.last_paid_at, s.discount_percent, s.discount_until, s.created_at from public.subscription s where s.company_id = $1`
	if lock {
		sql += " for update"
	}
	var s Subscription
	var plan uuid.UUID
	var next *uuid.UUID
	err := q.QueryRow(ctx, sql, company).Scan(&s.CompanyID, &plan, &next, &s.Status, &s.TrialEndsAt, &s.PeriodStart,
		&s.PeriodEnd, &s.LastPaidAt, &s.DiscountPercent, &s.DiscountUntil, &s.CreatedAt)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	if s.Plan, err = ScanPlan(q.QueryRow(ctx, "select "+PlanColumns+" from public.plan p where p.id = $1", plan)); err != nil {
		return nil, core.DBErr(err)
	}
	if next != nil {
		if s.NextPlan, err = ScanPlan(q.QueryRow(ctx, "select "+PlanColumns+" from public.plan p where p.id = $1", *next)); err != nil {
			return nil, core.DBErr(err)
		}
	}
	if s.Users, s.Stores, err = Usage(ctx, q, company); err != nil {
		return nil, err
	}
	if s.FiscalDocuments, err = fiscal.MonthDocuments(ctx, q, company, time.Now()); err != nil {
		return nil, err
	}
	if s.Credit, err = Credit(ctx, q, company); err != nil {
		return nil, err
	}
	s.Open, err = ScanInvoice(q.QueryRow(ctx, "select "+InvoiceColumns+` from public.invoice i where i.company_id = $1
		and i.status = 'open' order by i.due_at, i.number limit 1`, company))
	if core.IsNoRows(err) {
		s.Open, err = nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &s, nil
}

// Usage is what the limits count: the users (active memberships and invitations still
// pending) and the stores of the company
func Usage(ctx context.Context, q core.Querier, company string) (users, stores int64, err error) {
	err = q.QueryRow(ctx, `select
		(select count(*) from membership m where m.tenant_id = $1 and m.status = 'active')
		+ (select count(*) from public.invitation i where i.company_id = $1 and i.status = 'pending' and i.expires_at > now()),
		(select count(*) from store s where s.tenant_id = $1)`, company).Scan(&users, &stores)
	return users, stores, core.DBErr(err)
}

// View is the subscription as the clients read it
func (s *Subscription) View() *core.Object {
	var next, discount, open any
	if s.NextPlan != nil {
		next = s.NextPlan.View()
	}
	if s.DiscountPercent != nil {
		discount = core.Scaled(*s.DiscountPercent, 2)
	}
	if s.Open != nil {
		open = s.Open.View()
	}
	return core.Obj("status", s.Status, "readOnly", s.Status == "read_only", "plan", s.Plan.View(), "nextPlan", next,
		"trialEndsAt", core.InstantPtr(s.TrialEndsAt), "periodStart", core.InstantPtr(s.PeriodStart),
		"periodEnd", core.InstantPtr(s.PeriodEnd), "lastPaidAt", core.InstantPtr(s.LastPaidAt),
		"usage", core.Obj("users", s.Users, "stores", s.Stores, "fiscalDocuments", s.FiscalDocuments), "discountPercent", discount,
		"discountUntil", core.InstantPtr(s.DiscountUntil), "credit", money(s.Credit), "openInvoice", open,
		"createdAt", core.Instant(s.CreatedAt))
}

// Start subscribes a new company to the default plan, in its trial; without a default, the
// first active public plan; without any plan, the company has no subscription (no limits)
func Start(tx *core.Tx, company string, trialDays int) error {
	var plan uuid.UUID
	err := tx.Row(`select id from public.plan where active and public order by is_default desc, sort_order, price limit 1`).Scan(&plan)
	if core.IsNoRows(err) {
		return nil
	}
	if err != nil {
		return core.DBErr(err)
	}
	return tx.X(`insert into public.subscription (company_id, plan_id, status, trial_ends_at, created_at)
		values ($1, $2, 'trialing', $3, $4)`, company, plan, tx.Now.AddDate(0, 0, trialDays), tx.Now)
}

// PlanLimit is 409 plan_limit for what passes the plan
func PlanLimit(detail string) error {
	return core.Conflict("plan_limit", detail+" Troque de plano em Configurações > Assinatura.")
}

func plural(n int32, one, many string) string {
	if n == 1 {
		return fmt.Sprintf("1 %s", one)
	}
	return fmt.Sprintf("%d %s", n, many)
}

// Fits is nil when the usage fits the plan, else 409 plan_limit
func Fits(p *Plan, users, stores int64) error {
	if p.MaxUsers != nil && users > int64(*p.MaxUsers) {
		return PlanLimit(fmt.Sprintf("O plano %s permite até %s, e a empresa tem %d (com os convites pendentes).", p.Name,
			plural(*p.MaxUsers, "usuário", "usuários"), users))
	}
	if p.MaxStores != nil && stores > int64(*p.MaxStores) {
		return PlanLimit(fmt.Sprintf("O plano %s permite até %s, e a empresa tem %d.", p.Name,
			plural(*p.MaxStores, "loja", "lojas"), stores))
	}
	return nil
}

// CheckUsers runs after a change that adds a user to the company (an invitation, its
// acceptance, a membership active again): the users must fit the plan. The subscription is
// locked, so two of these in parallel are counted one after the other.
func CheckUsers(tx *core.Tx) error {
	return check(tx, func(p *Plan, users, _ int64) error {
		if p.MaxUsers != nil && users > int64(*p.MaxUsers) {
			return PlanLimit(fmt.Sprintf("O plano %s permite até %s, contando os convites pendentes.", p.Name,
				plural(*p.MaxUsers, "usuário", "usuários")))
		}
		return nil
	})
}

// CheckStores runs after a store is created or restored: the stores must fit the plan
func CheckStores(tx *core.Tx) error {
	return check(tx, func(p *Plan, _, stores int64) error {
		if p.MaxStores != nil && stores > int64(*p.MaxStores) {
			return PlanLimit(fmt.Sprintf("O plano %s permite até %s.", p.Name, plural(*p.MaxStores, "loja", "lojas")))
		}
		return nil
	})
}

func check(tx *core.Tx, fits func(p *Plan, users, stores int64) error) error {
	s, err := Load(tx.Ctx(), tx, tx.Tenant, true)
	if err != nil || s == nil {
		return err
	}
	return fits(s.Plan, s.Users, s.Stores)
}
