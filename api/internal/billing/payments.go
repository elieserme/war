package billing

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"

	"decisao/internal/core"
)

// SyncPayment brings a payment of Mercado Pago to its invoice (the external reference):
// approved pays the open invoice and settles the subscription; refunded or charged back (by
// the panel of Mercado Pago, or a dispute) refunds what was left of a paid one. An approved
// payment of an invoice no longer open (a second Pix, a payment of a voided invoice) is
// refunded whole at Mercado Pago: the company is never charged twice. note says what was done
// with such a payment.
func SyncPayment(ctx context.Context, app *core.App, p *Payment) (inv *Invoice, note string, err error) {
	id, err := uuid.Parse(p.ExternalReference)
	if err != nil {
		return nil, "external_reference is not an invoice", nil
	}
	if err := app.DB.Global(ctx, func(q core.Querier) error {
		inv, err = LoadInvoice(ctx, q, id, "")
		return err
	}); err != nil {
		return nil, "", err
	}
	if inv == nil {
		return nil, "invoice not found", nil
	}
	tx, err := core.Begin(ctx, app, "", uuid.Nil)
	if err != nil {
		return nil, "", err
	}
	defer tx.Close()
	// The subscription first, then the invoice (the order of every change of the cobrança)
	s, err := Load(ctx, tx, inv.CompanyID, true)
	if err != nil {
		return nil, "", err
	}
	if inv, err = LoadInvoice(ctx, tx, id, ""); err != nil {
		return nil, "", err
	}
	payment := p.ID.String()
	changed, duplicate := false, false
	switch p.Status {
	case "approved":
		switch {
		case inv.Status == "open":
			if p.TransactionAmount.LessThan(inv.Total) {
				note = fmt.Sprintf("payment %s approved for %s, below invoice %d total %s: ignored",
					payment, p.TransactionAmount.StringFixed(2), inv.Number, inv.Total.StringFixed(2))
				slog.Warn("billing underpayment ignored", "payment", payment, "invoice", inv.ID,
					"paid", p.TransactionAmount.StringFixed(2), "total", inv.Total.StringFixed(2))
				break
			}
			if err := MarkPaid(tx, inv, p.Method(), p.TransactionAmount, &payment, nil); err != nil {
				return nil, "", err
			}
			if s != nil {
				if changed, err = Settle(tx, s, app.Settings.BillingGraceDays); err != nil {
					return nil, "", err
				}
			}
		case inv.PaymentID != nil && *inv.PaymentID == payment:
		default:
			duplicate = true
		}
	case "refunded", "charged_back":
		if inv.Status == "paid" && inv.PaymentID != nil && *inv.PaymentID == payment && inv.Refundable().IsPositive() {
			reason := "Estornado no Mercado Pago"
			if p.Status == "charged_back" {
				reason = "Contestação do pagamento (chargeback)"
			}
			if err := RecordRefund(tx, inv, inv.Refundable(), reason, nil, nil); err != nil {
				return nil, "", err
			}
		}
	}
	if inv, err = LoadInvoice(ctx, tx, id, ""); err != nil {
		return nil, "", err
	}
	if err := tx.Commit(); err != nil {
		return nil, "", err
	}
	if changed {
		app.Accesses.Invalidate()
	}
	if duplicate {
		note = fmt.Sprintf("payment %s approved for invoice %d, which is %s: refunded", payment, inv.Number, inv.Status)
		mp := NewMercadoPago(app.Settings)
		if mp == nil {
			return inv, note, fmt.Errorf("payment %s to refund, without Mercado Pago", payment)
		}
		if _, err := mp.RefundPayment(ctx, payment, nil, "duplicate-"+payment); err != nil {
			return inv, note, err
		}
	}
	return inv, note, nil
}

// webhook is POST /v1/billing/mercadopago/webhook, public: the notification of Mercado Pago,
// signed (x-signature) when MERCADOPAGO_WEBHOOK_SECRET is set. Each notification is kept in
// payment_event once; the payment is read from Mercado Pago, never taken from the body. An
// error answers 5xx, so Mercado Pago tries again.
func (h *handlers) webhook(c fiber.Ctx) error {
	ctx := c.Context()
	mp := NewMercadoPago(h.app.Settings)
	if mp == nil {
		return Unavailable()
	}
	raw := append([]byte(nil), c.Body()...)
	var body map[string]any
	decoder := json.NewDecoder(strings.NewReader(string(raw)))
	decoder.UseNumber()
	if len(raw) > 0 && decoder.Decode(&body) != nil {
		return core.NewProblem(http.StatusBadRequest, "bad_request", "Requisição inválida", "O corpo não é um JSON.")
	}
	text := func(v any) string {
		if v == nil {
			return ""
		}
		return strings.TrimSpace(fmt.Sprint(v))
	}
	data, _ := body["data"].(map[string]any)
	dataID := c.Query("data.id", text(data["id"]))
	topic := c.Query("type", text(body["type"]))
	if topic == "" {
		// The old IPN: ?topic=payment&id=...
		topic, dataID = c.Query("topic"), c.Query("id", dataID)
	}
	requestID := c.Get("x-request-id")
	secret := h.app.Settings.MercadoPagoWebhookSecret
	if secret == "" {
		return Unavailable()
	}
	if !SignatureValid(secret, c.Get("x-signature"), requestID, dataID) {
		return core.NewProblem(http.StatusUnauthorized, "invalid_signature", "Assinatura inválida",
			"A assinatura da notificação não confere.")
	}
	if topic == "payment" && dataID != "" && !paymentID.MatchString(dataID) {
		return core.BadRequest("Identificador de pagamento inválido.")
	}
	external := text(body["id"])
	if external == "" {
		external = strings.Join([]string{topic, dataID, text(body["action"]), requestID}, ":")
	}
	if len(raw) == 0 {
		raw = []byte("{}")
	}
	var event uuid.UUID
	var alreadyProcessed bool
	err := h.app.DB.Global(ctx, func(q core.Querier) error {
		err := q.QueryRow(ctx, `insert into public.payment_event (id, provider, external_id, topic, resource_id, payload, received_at)
			values ($1, 'mercadopago', $2, $3, $4, $5, now()) on conflict (provider, external_id) do nothing returning id`,
			core.NewID(), external, topic, dataID, string(raw)).Scan(&event)
		if core.IsNoRows(err) {
			if err := q.QueryRow(ctx, `select processed_at is not null, id from public.payment_event
				where provider = 'mercadopago' and external_id = $1`, external).Scan(&alreadyProcessed, &event); err != nil {
				return core.DBErr(err)
			}
			return nil
		}
		return core.DBErr(err)
	})
	if err != nil {
		return err
	}
	if alreadyProcessed {
		return core.OK(c, core.Obj("received", true))
	}
	done := func(note string, failure error) error {
		message := note
		if failure != nil {
			message = failure.Error()
		}
		var processed any
		if failure == nil {
			processed = core.Now()
		}
		updateCtx := context.WithoutCancel(ctx)
		if err := h.app.DB.Global(updateCtx, func(q core.Querier) error {
			_, err := q.Exec(updateCtx, `update public.payment_event set processed_at = $2,
				error = nullif($3, '') where id = $1`, event, processed, message)
			return core.DBErr(err)
		}); err != nil {
			return err
		}
		if failure != nil {
			return failure
		}
		return core.OK(c, core.Obj("received", true))
	}
	if topic != "payment" || dataID == "" {
		return done("ignored", nil)
	}
	payment, err := mp.GetPayment(ctx, dataID)
	if err != nil {
		return done("", err)
	}
	_, note, err := SyncPayment(ctx, h.app, payment)
	return done(note, err)
}
