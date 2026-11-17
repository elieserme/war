package billing

import (
	"context"
	"fmt"
	"net/http"
	"regexp"
	"strings"
	"time"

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
	g.GET("/invoices", h.invoices)
	g.GET("/invoices/:id", h.invoice)
	g.GET("/invoices/:id/checkout", h.checkout)
	g.POST("/invoices/:id/payments", h.payment)
	g.POST("/invoices/:id/confirm", h.confirm)
	g.POST("/mercadopago/webhook", h.webhook)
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
	// The open invoice follows the plan of the next month
	if s, err = Load(ctx, tx, tenant, false); err != nil {
		return err
	}
	if err := Reprice(tx, s); err != nil {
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

// manager is the caller with billing.manage (the owner)
func (h *handlers) manager(c fiber.Ctx) (*core.Caller, string, error) {
	caller, tenant, err := h.member(c)
	if err != nil {
		return nil, "", err
	}
	return caller, tenant, caller.Require("billing.manage")
}

// invoices is GET /v1/billing/invoices (billing.manage): the newest first
func (h *handlers) invoices(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.manager(c)
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	items := []any{}
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, "select count(*) from public.invoice i where i.company_id = $1 and i.status <> 'void'", tenant).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+InvoiceColumns+` from public.invoice i where i.company_id = $1 and i.status <> 'void'
			order by i.period_start desc, i.number desc limit $2 offset $3`, tenant, size, page*size)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			inv, err := ScanInvoice(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, inv.View())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}

// invoiceOf is the invoice of the company with its refunds, or 404
func (h *handlers) invoiceOf(c fiber.Ctx, tenant string) (*Invoice, *core.Object, error) {
	ctx := c.Context()
	id, err := core.PathID(c, "id")
	if err != nil {
		return nil, nil, err
	}
	var inv *Invoice
	var view *core.Object
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if inv, err = LoadInvoice(ctx, q, id, tenant); err != nil || inv == nil {
			return err
		}
		refunds, err := Refunds(ctx, q, id)
		view = inv.View().Set("refunds", refunds)
		return err
	}); err != nil {
		return nil, nil, err
	}
	if inv == nil {
		return nil, nil, core.NotFound()
	}
	return inv, view, nil
}

// invoice is GET /v1/billing/invoices/{id} (billing.manage), with its refunds
func (h *handlers) invoice(c fiber.Ctx) error {
	_, tenant, err := h.manager(c)
	if err != nil {
		return err
	}
	_, view, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

func notOpen(inv *Invoice) error {
	return core.Conflict("invoice_not_open", fmt.Sprintf("A fatura %d não está em aberto.", inv.Number))
}

// mercadoPago is the client, or 503 billing_unavailable without the token or the public key
func (h *handlers) mercadoPago() (*MercadoPago, error) {
	mp := NewMercadoPago(h.app.Settings)
	if mp == nil || h.app.Settings.MercadoPagoPublicKey == "" {
		return nil, Unavailable()
	}
	return mp, nil
}

// paymentView is a payment as the frontend shows it: a Pix with its QR code
func paymentView(p *Payment) *core.Object {
	var pix any
	if data := p.PointOfInteraction.TransactionData; p.Method() == "pix" && data.QRCode != "" {
		pix = core.Obj("qrCode", data.QRCode, "qrCodeBase64", data.QRCodeBase64, "ticketUrl", data.TicketURL,
			"expiresAt", core.InstantPtr(p.DateOfExpiration))
	}
	return core.Obj("id", p.ID.String(), "status", p.Status, "statusDetail", p.StatusDetail, "paymentMethod", p.Method(), "pix", pix)
}

// waitingPix is the Pix of the invoice still to be paid (its total, a few minutes left), so
// the owner sees the same QR code again instead of a second Pix; nil when there is none. A
// Pix paid meanwhile pays the invoice.
func (h *handlers) waitingPix(ctx context.Context, mp *MercadoPago, inv *Invoice) (*Payment, error) {
	if inv.PendingPaymentID == nil {
		return nil, nil
	}
	p, err := mp.GetPayment(ctx, *inv.PendingPaymentID)
	if err != nil {
		return nil, err
	}
	if p.Status == "approved" {
		_, _, err := SyncPayment(ctx, h.app, p)
		return p, err
	}
	if p.Method() != "pix" || p.Status != "pending" || !p.TransactionAmount.Equal(inv.Total) ||
		p.DateOfExpiration == nil || p.DateOfExpiration.Before(core.Now().Add(2*time.Minute)) {
		return nil, nil
	}
	return p, nil
}

// checkout is GET /v1/billing/invoices/{id}/checkout (billing.manage): what the Payment Brick of
// the frontend needs to pay the open invoice (the public key, the amount, the e-mail of the
// payer) and the Pix still waiting, if any
func (h *handlers) checkout(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.manager(c)
	if err != nil {
		return err
	}
	inv, _, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	if inv.Status != "open" {
		return notOpen(inv)
	}
	mp, err := h.mercadoPago()
	if err != nil {
		return err
	}
	waiting, err := h.waitingPix(ctx, mp, inv)
	if err != nil {
		return err
	}
	var pending any
	if waiting != nil && waiting.Status != "approved" {
		pending = paymentView(waiting)
	}
	return core.OK(c, core.Obj("publicKey", h.app.Settings.MercadoPagoPublicKey, "amount", money(inv.Total),
		"payerEmail", caller.Email, "pending", pending))
}

type paymentRequest struct {
	PaymentMethodID *string `json:"paymentMethodId"`
	Token           *string `json:"token"`
	IssuerID        *string `json:"issuerId"`
	Payer           *struct {
		Email          *string `json:"email"`
		Identification *struct {
			Type   *string `json:"type"`
			Number *string `json:"number"`
		} `json:"identification"`
	} `json:"payer"`
}

var (
	methodPattern   = regexp.MustCompile(`^[a-z_]{2,30}$`)
	tokenPattern    = regexp.MustCompile(`^[A-Za-z0-9_-]{8,200}$`)
	documentPattern = regexp.MustCompile(`^[0-9]{11}$|^[0-9]{14}$`)
)

// read is the request checked, as the client of Mercado Pago takes it
func (r *paymentRequest) read(caller *core.Caller) (PaymentRequest, error) {
	var e core.Errors
	out := PaymentRequest{Email: caller.Email}
	if r.PaymentMethodID == nil || !methodPattern.MatchString(*r.PaymentMethodID) {
		e.Add("paymentMethodId", "deve ser pix ou a bandeira do cartão")
	} else {
		out.PaymentMethodID = *r.PaymentMethodID
	}
	if out.PaymentMethodID != "pix" && out.PaymentMethodID != "" {
		if r.Token == nil || !tokenPattern.MatchString(*r.Token) {
			e.Add("token", "deve ser o token do cartão")
		} else {
			out.Token = *r.Token
		}
		if r.IssuerID != nil && *r.IssuerID != "" {
			if !paymentID.MatchString(*r.IssuerID) {
				e.Add("issuerId", "deve ser um número")
			}
			out.IssuerID = *r.IssuerID
		}
	}
	if r.Payer != nil {
		if r.Payer.Email != nil && *r.Payer.Email != "" {
			if !strings.Contains(*r.Payer.Email, "@") || len(*r.Payer.Email) > 254 {
				e.Add("payer.email", "deve ser um e-mail")
			}
			out.Email = strings.TrimSpace(*r.Payer.Email)
		}
		if id := r.Payer.Identification; id != nil && id.Number != nil && *id.Number != "" {
			number := strings.Map(func(r rune) rune {
				if r >= '0' && r <= '9' {
					return r
				}
				return -1
			}, *id.Number)
			if !documentPattern.MatchString(number) {
				e.Add("payer.identification.number", "deve ser um CPF ou um CNPJ")
			}
			out.DocumentType, out.DocumentNumber = "CPF", number
			if len(number) == 14 {
				out.DocumentType = "CNPJ"
			}
		}
	}
	return out, e.Check()
}

// rejected is 422 payment_rejected, with why, as Mercado Pago says it (status_detail)
func rejected(p *Payment) error {
	reasons := map[string]string{
		"cc_rejected_insufficient_amount":      "O cartão não tem limite para este valor.",
		"cc_rejected_bad_filled_security_code": "O código de segurança do cartão não confere.",
		"cc_rejected_bad_filled_date":          "A validade do cartão não confere.",
		"cc_rejected_bad_filled_card_number":   "O número do cartão não confere.",
		"cc_rejected_bad_filled_other":         "Confira os dados do cartão.",
		"cc_rejected_call_for_authorize":       "O banco do cartão pede que você autorize o pagamento. Ligue para ele e tente de novo.",
		"cc_rejected_card_disabled":            "O cartão está desativado. Fale com o banco ou use outro.",
		"cc_rejected_duplicated_payment":       "Um pagamento igual acabou de ser feito. Use outro cartão ou aguarde.",
		"cc_rejected_high_risk":                "O pagamento foi recusado pela análise de segurança. Tente Pix ou outro cartão.",
		"cc_rejected_max_attempts":             "Muitas tentativas com este cartão. Use outro ou Pix.",
	}
	reason, ok := reasons[p.StatusDetail]
	if !ok {
		reason = "O pagamento foi recusado. Tente outro cartão ou Pix."
	}
	return core.NewProblem(http.StatusUnprocessableEntity, "payment_rejected", "Pagamento recusado", reason)
}

// payment is POST /v1/billing/invoices/{id}/payments (billing.manage): the payment of the open
// invoice by the Checkout Transparente. The card is paid now (approved: the invoice is paid;
// rejected: 422 payment_rejected); a Pix answers its QR code, kept in pending_payment_id and
// shown again while it can be paid. X-Idempotency-Key (a uuid) makes a retry the same payment.
func (h *handlers) payment(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.manager(c)
	if err != nil {
		return err
	}
	inv, _, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var raw paymentRequest
	if err := body.Parse("request", &raw); err != nil {
		return err
	}
	request, err := raw.read(caller)
	if err != nil {
		return err
	}
	if inv.Status != "open" {
		return notOpen(inv)
	}
	mp, err := h.mercadoPago()
	if err != nil {
		return err
	}
	if request.PaymentMethodID == "pix" {
		waiting, err := h.waitingPix(ctx, mp, inv)
		if err != nil {
			return err
		}
		if waiting != nil {
			return h.paymentAnswer(c, tenant, waiting)
		}
	}
	key := c.Get("X-Idempotency-Key")
	if _, err := uuid.Parse(key); err != nil {
		key = core.NewID().String()
	}
	p, err := mp.CreatePayment(ctx, h.app.Settings, inv, request, "payment-"+key)
	if err != nil {
		return err
	}
	switch {
	case p.Status == "approved":
		if _, _, err := SyncPayment(ctx, h.app, p); err != nil {
			return err
		}
	case p.Waiting():
		tx, err := core.Begin(ctx, h.app, "", caller.UserID)
		if err != nil {
			return err
		}
		defer tx.Close()
		if err := tx.X("update public.invoice set pending_payment_id = $2, updated_at = $3 where id = $1 and status = 'open'",
			inv.ID, p.ID.String(), tx.Now); err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
	default:
		return rejected(p)
	}
	return h.paymentAnswer(c, tenant, p)
}

// paymentAnswer is the payment with the invoice as it is now
func (h *handlers) paymentAnswer(c fiber.Ctx, tenant string, p *Payment) error {
	_, view, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	return core.OK(c, core.Obj("payment", paymentView(p), "invoice", view))
}

type confirmRequest struct {
	PaymentID *string `json:"paymentId"`
}

// confirm is POST /v1/billing/invoices/{id}/confirm (billing.manage): while a Pix (or a card in
// review) waits, the frontend asks the API to read the payment from Mercado Pago, without
// waiting for the webhook (which does not reach a local API)
func (h *handlers) confirm(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.manager(c)
	if err != nil {
		return err
	}
	inv, _, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var request confirmRequest
	if err := body.Parse("request", &request); err != nil {
		return err
	}
	if request.PaymentID == nil || !paymentID.MatchString(*request.PaymentID) {
		return core.Invalid("paymentId", "deve ser o número do pagamento")
	}
	mp, err := h.mercadoPago()
	if err != nil {
		return err
	}
	payment, err := mp.GetPayment(ctx, *request.PaymentID)
	if err != nil {
		return err
	}
	if payment.ExternalReference != inv.ID.String() {
		return core.Invalid("paymentId", "não é um pagamento desta fatura")
	}
	if _, _, err := SyncPayment(ctx, h.app, payment); err != nil {
		return err
	}
	_, view, err := h.invoiceOf(c, tenant)
	if err != nil {
		return err
	}
	return core.OK(c, view.Set("paymentStatus", payment.Status))
}

var paymentID = regexp.MustCompile(`^[0-9]{1,30}$`)
