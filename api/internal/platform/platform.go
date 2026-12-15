// Package platform is the API of who runs the SaaS (10): the operators and, later, the
// partners. Its routes live under /v1/platform with tokens of their own (core.IssuePlatform):
// sign in with password and TOTP, the companies and the user accounts of every company, with
// their block, the platform accounts and the audit of what each one did.
//
// The platform reads and writes the global tables (company, custom_user, user_company) across
// the companies, never the tables of a company. Every change made by an account is written
// to platform_audit in the same transaction.
package platform

import (
	"context"
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

type handlers struct{ app *core.App }

// Routes adds /v1/platform
func Routes(app *core.App, r *core.Router) {
	h := &handlers{app: app}
	g := r.Group("/v1/platform")
	g.POST("/auth/signin", h.signin)
	g.POST("/auth/verify", h.verify)
	g.POST("/auth/refresh", h.refresh)
	g.POST("/auth/signout", h.signout)
	g.GET("/auth/me", h.me)
	g.PUT("/auth/password", h.changePassword)
	g.GET("/companies", h.companies)
	g.GET("/companies/:id", h.company)
	g.POST("/companies/:id/block", h.blockCompany)
	g.POST("/companies/:id/unblock", h.unblockCompany)
	g.GET("/users", h.users)
	g.GET("/users/:id", h.user)
	g.POST("/users/:id/block", h.blockUser)
	g.POST("/users/:id/unblock", h.unblockUser)
	g.POST("/users/:id/signout", h.signoutUser)
	g.POST("/users/:id/reset-mfa", h.resetUserMFA)
	g.POST("/users/:id/disable-social-login", h.disableUserSocialLogin)
	g.POST("/users/:id/enable-social-login", h.enableUserSocialLogin)
	g.GET("/accounts", h.accounts)
	g.POST("/accounts", h.createAccount)
	g.PUT("/accounts/:id", h.updateAccount)
	g.POST("/accounts/:id/block", h.blockAccount)
	g.POST("/accounts/:id/unblock", h.unblockAccount)
	g.POST("/accounts/:id/reset-mfa", h.resetMFA)
	g.GET("/audit", h.audit)
	g.GET("/plans", h.plans)
	g.POST("/plans", h.createPlan)
	g.PUT("/plans/:id", h.updatePlan)
	g.POST("/companies/:id/subscription/plan", h.setCompanyPlan)
	g.POST("/companies/:id/subscription/trial", h.extendTrial)
	g.PUT("/companies/:id/subscription/discount", h.discount)
	g.POST("/companies/:id/credits", h.grantCredit)
	g.GET("/invoices", h.invoices)
	g.GET("/invoices/:id", h.invoice)
	g.POST("/invoices/:id/refund", h.refund)
	g.POST("/invoices/:id/mark-paid", h.markPaid)
	g.POST("/invoices/:id/due-date", h.dueDate)
	// The partners (P5): the operator's
	g.GET("/partners", h.partners)
	g.POST("/partners", h.createPartner)
	g.GET("/partners/:id", h.partner)
	g.PUT("/partners/:id", h.updatePartner)
	g.GET("/partners/:id/companies", h.byPartner((*handlers).partnerCompanies))
	g.GET("/partners/:id/commissions", h.byPartner((*handlers).partnerCommissions))
	g.GET("/partners/:id/payouts", h.byPartner((*handlers).partnerPayouts))
	g.POST("/partners/:id/payouts", h.createPayout)
	g.PUT("/companies/:id/partner", h.setCompanyPartner)
	// The portal of a partner's account
	g.GET("/partner", h.partnerMe)
	g.GET("/partner/companies", h.ofCaller((*handlers).partnerCompanies))
	g.GET("/partner/commissions", h.ofCaller((*handlers).partnerCommissions))
	g.GET("/partner/payouts", h.ofCaller((*handlers).partnerPayouts))
	// The dashboard and the reports (P6)
	g.GET("/dashboard", h.dashboard)
	g.GET("/reports/:name", h.platformReport)
}

// operator is the caller when it is an operator
func (h *handlers) operator(c fiber.Ctx) (*core.PlatformCaller, error) {
	caller, err := h.app.PlatformAuthenticate(c)
	if err != nil {
		return nil, err
	}
	return caller, caller.Operator()
}

// begin is a transaction of the global tables, by the account
func (h *handlers) begin(c fiber.Ctx, caller *core.PlatformCaller) (*core.Tx, error) {
	actor := uuid.Nil
	if caller != nil {
		actor = caller.AccountID
	}
	return core.Begin(c.Context(), h.app, "", actor)
}

// read runs fn on a connection of the global tables
func (h *handlers) read(ctx context.Context, fn func(q core.Querier) error) error {
	return h.app.DB.Global(ctx, fn)
}

// like is the pattern of a search: the text with its % and _ escaped, between %
func like(text string) string {
	text = strings.NewReplacer(`\`, `\\`, `%`, `\%`, `_`, `\_`).Replace(strings.TrimSpace(text))
	return "%" + text + "%"
}

// reasonRequest is the body of a block: why, kept and shown
type reasonRequest struct {
	Reason *string `json:"reason"`
}

func readReason(c fiber.Ctx) (*string, error) {
	body, err := core.ReadBody(c)
	if err != nil {
		return nil, err
	}
	var request reasonRequest
	if len(c.Body()) > 0 {
		if err := body.Parse("request", &request); err != nil {
			return nil, err
		}
	}
	var e core.Errors
	core.Check(&e, "reason", text(request.Reason), []core.Rule{core.NotBlank, core.Max(500)})
	if err := e.Check(); err != nil {
		return nil, err
	}
	reason := strings.TrimSpace(*request.Reason)
	return &reason, nil
}

func text(p *string) any {
	if p == nil {
		return nil
	}
	return *p
}

func ptr[T any](v T) *T { return &v }

// client is where a request comes from, kept with its session
func client(c fiber.Ctx) (ip, userAgent *string) {
	address := core.ClientIP(c)
	agent := c.Get("User-Agent")
	if len(agent) > 500 {
		agent = agent[:500]
	}
	if agent == "" {
		return &address, nil
	}
	return &address, &agent
}
