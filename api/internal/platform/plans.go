package platform

import (
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/billing"
	"decisao/internal/core"
)

// The plans of the SaaS (10 §2, §3.3), for the operators: never deleted (a subscription points
// to its plan), only deactivated; one, the default, is the plan of the signup. A plan not
// public is offered by the operators only (a deal with one company).

// plans is GET /v1/platform/plans: every plan, with how many companies are on it
func (h *handlers) plans(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	items := []any{}
	if err := h.read(ctx, func(q core.Querier) error {
		rows, err := q.Query(ctx, "select "+billing.PlanColumns+`,
			(select count(*) from subscription s where s.plan_id = p.id and s.status <> 'canceled')
			from plan p order by p.active desc, p.sort_order, p.price`)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var p billing.Plan
			var companies int64
			if err := rows.Scan(&p.ID, &p.Code, &p.Name, &p.Description, &p.Price, &p.MaxUsers, &p.MaxStores, &p.Active,
				&p.Public, &p.IsDefault, &p.SortOrder, &p.CreatedAt, &p.MaxFiscalDocuments, &companies); err != nil {
				return core.DBErr(err)
			}
			items = append(items, p.View().Set("companies", companies))
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, items)
}

type planRequest struct {
	Code        *string          `json:"code"`
	Name        *string          `json:"name"`
	Description *string          `json:"description"`
	Price       *decimal.Decimal `json:"price"`
	MaxUsers    *int32           `json:"maxUsers"`
	MaxStores   *int32           `json:"maxStores"`
	// The notas a month (11 §11.3); null: no limit
	MaxFiscalDocuments *int32 `json:"maxFiscalDocuments"`
	Active             *bool  `json:"active"`
	Public             *bool  `json:"public"`
	IsDefault          *bool  `json:"isDefault"`
	SortOrder          *int32 `json:"sortOrder"`
}

func readPlan(c fiber.Ctx) (*planRequest, error) {
	body, err := core.ReadBody(c)
	if err != nil {
		return nil, err
	}
	var r planRequest
	if err := body.Parse("request", &r); err != nil {
		return nil, err
	}
	var e core.Errors
	core.Check(&e, "code", text(r.Code), []core.Rule{core.NotBlank, core.Max(50),
		core.PatternMsg(`^[a-z0-9_-]+$`, "só letras minúsculas, números, - e _")})
	core.Check(&e, "name", text(r.Name), []core.Rule{core.NotBlank, core.Max(100)})
	core.Check(&e, "description", text(r.Description), []core.Rule{core.Max(500)})
	switch {
	case r.Price == nil:
		e.Add("price", "não deve ser nulo")
	case r.Price.IsNegative():
		e.Add("price", "deve ser maior que ou igual à 0")
	case !r.Price.Equal(r.Price.Round(2)):
		e.Add("price", "no máximo 2 casas decimais")
	case r.Price.GreaterThanOrEqual(decimal.New(1, 10)):
		e.Add("price", "grande demais")
	}
	if r.MaxUsers != nil && *r.MaxUsers < 1 {
		e.Add("maxUsers", "deve ser maior que ou igual à 1, ou nulo (sem limite)")
	}
	if r.MaxStores != nil && *r.MaxStores < 1 {
		e.Add("maxStores", "deve ser maior que ou igual à 1, ou nulo (sem limite)")
	}
	if r.MaxFiscalDocuments != nil && *r.MaxFiscalDocuments < 1 {
		e.Add("maxFiscalDocuments", "deve ser maior que ou igual à 1, ou nulo (sem limite)")
	}
	if r.Active == nil {
		r.Active = ptr(true)
	}
	if r.Public == nil {
		r.Public = ptr(true)
	}
	if r.IsDefault == nil {
		r.IsDefault = ptr(false)
	}
	if r.SortOrder == nil {
		r.SortOrder = ptr(int32(0))
	}
	if *r.IsDefault && !(*r.Active && *r.Public) {
		e.Add("isDefault", "o plano padrão é ativo e público")
	}
	if err := e.Check(); err != nil {
		return nil, err
	}
	*r.Code = strings.TrimSpace(*r.Code)
	*r.Name = strings.TrimSpace(*r.Name)
	return &r, nil
}

// savePlan writes the plan (id new or existing): a new default takes the place of the old;
// the default is never left without another
func savePlan(tx *core.Tx, id uuid.UUID, r *planRequest, create bool) error {
	var taken bool
	if err := tx.Row("select exists (select 1 from plan where code = $1 and id <> $2)", *r.Code, id).Scan(&taken); err != nil {
		return core.DBErr(err)
	}
	if taken {
		return core.Conflict("duplicate", "Já existe um plano com este código.")
	}
	if !create && !*r.IsDefault {
		var wasDefault bool
		if err := tx.Row("select is_default from plan where id = $1", id).Scan(&wasDefault); err != nil {
			return core.DBErr(err)
		}
		if wasDefault {
			return core.Invalid("isDefault", "marque outro plano como padrão antes")
		}
	}
	if *r.IsDefault {
		if err := tx.X("update plan set is_default = false, updated_at = $1 where is_default and id <> $2", tx.Now, id); err != nil {
			return err
		}
	}
	if create {
		return tx.X(`insert into plan (id, code, name, description, price, max_users, max_stores, active, public, is_default,
			sort_order, created_at, max_fiscal_documents) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)`, id,
			*r.Code, *r.Name, r.Description, *r.Price, r.MaxUsers, r.MaxStores, *r.Active, *r.Public, *r.IsDefault, *r.SortOrder,
			tx.Now, r.MaxFiscalDocuments)
	}
	return tx.X(`update plan set code = $2, name = $3, description = $4, price = $5, max_users = $6, max_stores = $7,
		active = $8, public = $9, is_default = $10, sort_order = $11, updated_at = $12, max_fiscal_documents = $13 where id = $1`,
		id, *r.Code, *r.Name, r.Description, *r.Price, r.MaxUsers, r.MaxStores, *r.Active, *r.Public, *r.IsDefault, *r.SortOrder,
		tx.Now, r.MaxFiscalDocuments)
}

func planView(tx *core.Tx, id uuid.UUID) (*core.Object, error) {
	p, err := billing.ScanPlan(tx.Row("select "+billing.PlanColumns+" from plan p where p.id = $1", id))
	if err != nil {
		return nil, core.DBErr(err)
	}
	return p.View(), nil
}

// createPlan is POST /v1/platform/plans
func (h *handlers) createPlan(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	r, err := readPlan(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	id := core.NewID()
	if err := savePlan(tx, id, r, true); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "plan.created", "plan", id.String(), map[string]any{"code": *r.Code}); err != nil {
		return err
	}
	view, err := planView(tx, id)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.Created(c, view, "/v1/platform/plans/"+id.String())
}

// updatePlan is PUT /v1/platform/plans/{id}: the whole plan; a new price is charged from the
// next invoice of each company on it
func (h *handlers) updatePlan(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	r, err := readPlan(c)
	if err != nil {
		return err
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	var found bool
	if err := tx.Row("select exists (select 1 from plan where id = $1 for update)", id).Scan(&found); err != nil {
		return core.DBErr(err)
	}
	if !found {
		return core.NotFound()
	}
	if err := savePlan(tx, id, r, false); err != nil {
		return err
	}
	if err := core.PlatformAudit(tx, caller, "plan.updated", "plan", id.String(), map[string]any{"code": *r.Code,
		"price": core.Scaled(*r.Price, 2)}); err != nil {
		return err
	}
	view, err := planView(tx, id)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, view)
}

type subscriptionPlanRequest struct {
	PlanID *uuid.UUID `json:"planId"`
}

// setCompanyPlan is POST /v1/platform/companies/{id}/subscription/plan: the operator moves the
// company to any active plan now (public or not), even when its usage passes the limits (it
// then only cannot grow); a change scheduled by the owner is dropped
func (h *handlers) setCompanyPlan(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r subscriptionPlanRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	if r.PlanID == nil {
		return core.Invalid("planId", "não deve ser nulo")
	}
	return h.changeSubscription(c, caller, "subscription.plan_changed", func(tx *core.Tx, s *billing.Subscription) (map[string]any, error) {
		var code string
		err := tx.Row("select code from plan where id = $1 and active", *r.PlanID).Scan(&code)
		if core.IsNoRows(err) {
			return nil, core.InvalidReference("planId")
		}
		if err != nil {
			return nil, core.DBErr(err)
		}
		if err := tx.X(`update subscription set plan_id = $1, next_plan_id = null, updated_at = $2 where company_id = $3`,
			*r.PlanID, tx.Now, s.CompanyID); err != nil {
			return nil, err
		}
		return map[string]any{"from": s.Plan.Code, "to": code}, h.repriced(tx, s.CompanyID)
	})
}

type trialRequest struct {
	TrialEndsAt *time.Time `json:"trialEndsAt"`
}

// extendTrial is POST /v1/platform/companies/{id}/subscription/trial: a new end of the trial, in
// the future; a company read only that never paid goes back to its trial
func (h *handlers) extendTrial(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r trialRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	if r.TrialEndsAt == nil {
		return core.Invalid("trialEndsAt", "não deve ser nulo")
	}
	if !r.TrialEndsAt.After(time.Now()) {
		return core.Invalid("trialEndsAt", "deve ser uma data futura")
	}
	return h.changeSubscription(c, caller, "subscription.trial_extended", func(tx *core.Tx, s *billing.Subscription) (map[string]any, error) {
		// Still in the trial: never paid a month (past due or read only by the first invoice)
		if s.PeriodEnd != nil || s.Status == "canceled" {
			return nil, core.Conflict("not_trialing", "A empresa não está no teste grátis.")
		}
		// The invoice of the old end goes; the job makes the one of the new end
		if err := billing.VoidOpen(tx, s.CompanyID); err != nil {
			return nil, err
		}
		if err := tx.X(`update subscription set trial_ends_at = $1, updated_at = $2 where company_id = $3`,
			*r.TrialEndsAt, tx.Now, s.CompanyID); err != nil {
			return nil, err
		}
		end := *r.TrialEndsAt
		s.TrialEndsAt = &end
		return map[string]any{"trialEndsAt": core.Instant(end)}, h.settle(tx, s)
	})
}

func (h *handlers) changeSubscription(c fiber.Ctx, caller *core.PlatformCaller, action string,
	change func(*core.Tx, *billing.Subscription) (map[string]any, error)) error {
	id := c.Params("id")
	if err := core.CheckTenant(id); err != nil {
		return core.NotFound()
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	s, err := billing.Load(tx.Ctx(), tx, id, true)
	if err != nil {
		return err
	}
	if s == nil {
		return core.NotFound()
	}
	data, err := change(tx, s)
	if err != nil {
		return err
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
