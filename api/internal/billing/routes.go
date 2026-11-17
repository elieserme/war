package billing

import (
	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

type handlers struct{ app *core.App }

// Routes adds /v1/billing: every member reads the subscription (the clients warn about the
// end of the trial and the read only); the owner (billing.manage) changes the plan. These
// routes write even when the company is read only (core.Authenticate), to pay.
func Routes(app *core.App, e *core.Router) {
	h := &handlers{app: app}
	g := e.Group("/v1/billing")
	g.GET("/subscription", h.subscription)
	g.GET("/plans", h.plans)
	g.PUT("/subscription/plan", h.changePlan)
}

// member is the caller with an active membership
func (h *handlers) member(c fiber.Ctx) (*core.Caller, string, error) {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return nil, "", err
	}
	tenant, err := caller.Company()
	if err != nil {
		return nil, "", err
	}
	if !caller.Access().Active {
		return nil, "", core.Forbidden(core.Inactive, "O acesso a esta empresa está suspenso.")
	}
	return caller, tenant, nil
}

// subscription is GET /v1/billing/subscription; 404 for a company without one
func (h *handlers) subscription(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.member(c)
	if err != nil {
		return err
	}
	var s *Subscription
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err = Load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return err
	}
	if s == nil {
		return core.NotFound()
	}
	return core.OK(c, s.View())
}

// plans is GET /v1/billing/plans: the active public plans, the cheapest first
func (h *handlers) plans(c fiber.Ctx) error {
	ctx := c.Context()
	if _, _, err := h.member(c); err != nil {
		return err
	}
	items := []any{}
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		rows, err := q.Query(ctx, "select "+PlanColumns+" from public.plan p where p.active and p.public order by p.sort_order, p.price")
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			p, err := ScanPlan(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, p.View())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.OK(c, items)
}

type planRequest struct {
	PlanID *uuid.UUID `json:"planId"`
}

// changePlan is PUT /v1/billing/subscription/plan (billing.manage): in the trial, or to a plan
// that costs as much or more, the plan changes now; to a cheaper one, at the end of the
// period (nextPlan). Either way the usage must fit the plan. The current plan again cancels
// a change scheduled.
func (h *handlers) changePlan(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.member(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request planRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	if request.PlanID == nil {
		return core.Invalid("planId", "não deve ser nulo")
	}
	if err := caller.Require("billing.manage"); err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	s, err := Load(ctx, tx, tenant, true)
	if err != nil {
		return err
	}
	if s == nil {
		return core.NotFound()
	}
	if s.Status == "canceled" {
		return core.Conflict("subscription_canceled", "A assinatura foi cancelada. Fale com o suporte.")
	}
	target, err := ScanPlan(tx.Row("select "+PlanColumns+" from public.plan p where p.id = $1 and p.active and p.public", *request.PlanID))
	if core.IsNoRows(err) {
		return core.InvalidReference("planId")
	}
	if err != nil {
		return core.DBErr(err)
	}
	switch {
	case target.ID == s.Plan.ID:
		err = tx.X("update public.subscription set next_plan_id = null, updated_at = $1 where company_id = $2", tx.Now, tenant)
	case s.Status == "trialing" || target.Price.GreaterThanOrEqual(s.Plan.Price):
		if err = Fits(target, s.Users, s.Stores); err == nil {
			err = tx.X("update public.subscription set plan_id = $1, next_plan_id = null, updated_at = $2 where company_id = $3",
				target.ID, tx.Now, tenant)
		}
	default:
		if err = Fits(target, s.Users, s.Stores); err == nil {
			err = tx.X("update public.subscription set next_plan_id = $1, updated_at = $2 where company_id = $3", target.ID, tx.Now, tenant)
		}
	}
	if err != nil {
		return err
	}
	if s, err = Load(ctx, tx, tenant, false); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	return core.OK(c, s.View())
}
