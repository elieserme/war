package platform

import (
	"fmt"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/billing"
	"decisao/internal/core"
)

// The invoices of every company, for the operators (10 §3.4): the list, the refunds (by
// Mercado Pago when paid there), the payment made outside it, and a new due date; and, on the
// subscription, the discounts and the credits. Every change is audited.

// invoices is GET /v1/platform/invoices?q=&status=&companyId=: the newest first
func (h *handlers) invoices(c fiber.Ctx) error {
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
	company, _ := origin.Param("companyId")
	q = strings.TrimSpace(q)
	where := `($1 = '' or i.company_name ilike $2 or i.company_id = upper($1) or i.number::text = $1)
		and ($3 = '' or i.status = $3 or ($3 = 'overdue' and i.status = 'open' and i.due_at < now()))
		and ($4 = '' or i.company_id = $4)`
	args := []any{q, like(q), status, company}
	items := []any{}
	var total int64
	if err := h.read(ctx, func(db core.Querier) error {
		if err := db.QueryRow(ctx, "select count(*) from invoice i where "+where, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := db.Query(ctx, "select "+billing.InvoiceColumns+" from invoice i where "+where+
			" order by i.created_at desc, i.number desc limit $5 offset $6", append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			inv, err := billing.ScanInvoice(rows)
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

// invoiceView is the invoice with its refunds
func (h *handlers) invoiceView(c fiber.Ctx, id uuid.UUID) error {
	ctx := c.Context()
	var view *core.Object
	if err := h.read(ctx, func(db core.Querier) error {
		inv, err := billing.LoadInvoice(ctx, db, id, "")
		if err != nil || inv == nil {
			return err
		}
		refunds, err := billing.Refunds(ctx, db, id)
		view = inv.View().Set("refunds", refunds)
		return err
	}); err != nil {
		return err
	}
	if view == nil {
		return core.NotFound()
	}
	return core.OK(c, view)
}

// invoice is GET /v1/platform/invoices/{id}
func (h *handlers) invoice(c fiber.Ctx) error {
	if _, err := h.operator(c); err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	return h.invoiceView(c, id)
}

// changeInvoice runs change on the invoice of the path, with its subscription locked first
// (nil for a company deleted), audits it and answers the invoice
func (h *handlers) changeInvoice(c fiber.Ctx, caller *core.PlatformCaller, action string,
	change func(*core.Tx, *billing.Subscription, *billing.Invoice) (map[string]any, error)) error {
	ctx := c.Context()
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	var company string
	if err := h.read(ctx, func(db core.Querier) error {
		inv, err := billing.LoadInvoice(ctx, db, id, "")
		if inv != nil {
			company = inv.CompanyID
		}
		return err
	}); err != nil {
		return err
	}
	if company == "" {
		return core.NotFound()
	}
	tx, err := h.begin(c, caller)
	if err != nil {
		return err
	}
	defer tx.Close()
	s, err := billing.Load(ctx, tx, company, true)
	if err != nil {
		return err
	}
	inv, err := billing.LoadInvoice(ctx, tx, id, "")
	if err != nil {
		return err
	}
	data, err := change(tx, s, inv)
	if err != nil {
		return err
	}
	if data == nil {
		data = map[string]any{}
	}
	data["number"], data["company"] = inv.Number, inv.CompanyID
	if err := core.PlatformAudit(tx, caller, action, "invoice", id.String(), data); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	h.app.Accesses.Invalidate()
	return h.invoiceView(c, id)
}

// settle moves the subscription after a change of its invoices
func (h *handlers) settle(tx *core.Tx, s *billing.Subscription) error {
	if s == nil {
		return nil
	}
	_, err := billing.Settle(tx, s, h.app.Settings.BillingGraceDays)
	return err
}

func readJSON(c fiber.Ctx, v any) error {
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	return body.Parse("request", v)
}

// money checks a value in reais: positive, with 2 decimals at most, up to max
func checkMoney(e *core.Errors, field string, v *decimal.Decimal, max decimal.Decimal) {
	switch {
	case v == nil:
		e.Add(field, "não deve ser nulo")
	case !v.IsPositive():
		e.Add(field, "deve ser maior que 0")
	case !v.Equal(v.Round(2)):
		e.Add(field, "no máximo 2 casas decimais")
	case v.GreaterThan(max):
		e.Add(field, "deve ser menor que ou igual à "+max.StringFixed(2))
	}
}

type refundRequest struct {
	Amount *decimal.Decimal `json:"amount"`
	Reason *string          `json:"reason"`
}

// refund is POST /v1/platform/invoices/{id}/refund: { amount (empty: all that is left), reason };
// a payment of Mercado Pago is refunded there; a manual one was given back outside
func (h *handlers) refund(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	var r refundRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	return h.changeInvoice(c, caller, "invoice.refunded", func(tx *core.Tx, _ *billing.Subscription, inv *billing.Invoice) (map[string]any, error) {
		if inv.Status != "paid" || !inv.Refundable().IsPositive() {
			return nil, core.Conflict("invoice_not_paid", fmt.Sprintf("A fatura %d não tem valor pago a reembolsar.", inv.Number))
		}
		rest := inv.Refundable()
		amount := rest
		if r.Amount != nil {
			amount = *r.Amount
		}
		var e core.Errors
		checkMoney(&e, "amount", &amount, rest)
		core.Check(&e, "reason", text(r.Reason), []core.Rule{core.NotBlank, core.Max(500)})
		if err := e.Check(); err != nil {
			return nil, err
		}
		var refundID *string
		if inv.PaymentID != nil && inv.PaymentMethod != nil && *inv.PaymentMethod != "manual" && *inv.PaymentMethod != "credit" {
			mp := billing.NewMercadoPago(h.app.Settings)
			if mp == nil {
				return nil, billing.Unavailable()
			}
			var part *decimal.Decimal
			if !amount.Equal(inv.Paid()) {
				part = &amount
			}
			key := fmt.Sprintf("refund-%s-%s-%s", inv.ID, inv.Refunded.StringFixed(2), amount.StringFixed(2))
			refund, err := mp.RefundPayment(tx.Ctx(), *inv.PaymentID, part, key)
			if err != nil {
				return nil, err
			}
			id := refund.ID.String()
			refundID = &id
		}
		if err := billing.RecordRefund(tx, inv, amount, strings.TrimSpace(*r.Reason), refundID, &caller.AccountID); err != nil {
			return nil, err
		}
		return map[string]any{"amount": core.Scaled(amount, 2), "reason": strings.TrimSpace(*r.Reason)}, nil
	})
}

type markPaidRequest struct {
	Note *string `json:"note"`
}

// markPaid is POST /v1/platform/invoices/{id}/mark-paid: { note }, the invoice paid outside
// Mercado Pago (manual)
func (h *handlers) markPaid(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	var r markPaidRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	var e core.Errors
	core.Check(&e, "note", text(r.Note), []core.Rule{core.NotBlank, core.Max(500)})
	if err := e.Check(); err != nil {
		return err
	}
	return h.changeInvoice(c, caller, "invoice.marked_paid", func(tx *core.Tx, s *billing.Subscription, inv *billing.Invoice) (map[string]any, error) {
		if inv.Status != "open" {
			return nil, core.Conflict("invoice_not_open", fmt.Sprintf("A fatura %d não está em aberto.", inv.Number))
		}
		note := strings.TrimSpace(*r.Note)
		if err := billing.MarkPaid(tx, inv, "manual", inv.Total, nil, &note); err != nil {
			return nil, err
		}
		return map[string]any{"note": note, "total": core.Scaled(inv.Total, 2)}, h.settle(tx, s)
	})
}

type dueRequest struct {
	DueAt *time.Time `json:"dueAt"`
}

// dueDate is POST /v1/platform/invoices/{id}/due-date: { dueAt } in the future; a company read
// only or past due by it goes back to active (or trialing)
func (h *handlers) dueDate(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	var r dueRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	if r.DueAt == nil {
		return core.Invalid("dueAt", "não deve ser nulo")
	}
	if !r.DueAt.After(time.Now()) {
		return core.Invalid("dueAt", "deve ser uma data futura")
	}
	return h.changeInvoice(c, caller, "invoice.due_changed", func(tx *core.Tx, s *billing.Subscription, inv *billing.Invoice) (map[string]any, error) {
		if inv.Status != "open" {
			return nil, core.Conflict("invoice_not_open", fmt.Sprintf("A fatura %d não está em aberto.", inv.Number))
		}
		if err := tx.X(`update public.invoice set due_at = $2, due_soon_sent_at = null, overdue_sent_at = null,
			read_only_sent_at = null, updated_at = $3 where id = $1`, inv.ID, *r.DueAt, tx.Now); err != nil {
			return nil, err
		}
		return map[string]any{"from": core.Instant(inv.DueAt), "to": core.Instant(*r.DueAt)}, h.settle(tx, s)
	})
}

// repriced prices the open invoices again after a change of the subscription, and settles it
// when one got paid by the credits
func (h *handlers) repriced(tx *core.Tx, company string) error {
	s, err := billing.Load(tx.Ctx(), tx, company, false)
	if err != nil || s == nil {
		return err
	}
	if err := billing.Reprice(tx, s); err != nil {
		return err
	}
	return h.settle(tx, s)
}

type discountRequest struct {
	Percent *decimal.Decimal `json:"percent"`
	Months  *int32           `json:"months"`
}

// discount is PUT /v1/platform/companies/{id}/subscription/discount: { percent, months }, a
// discount on the invoices of the months that start in the next months (months null: all);
// percent null or 0 takes it away
func (h *handlers) discount(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	var r discountRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	off := r.Percent == nil || r.Percent.IsZero()
	var e core.Errors
	if !off {
		checkMoney(&e, "percent", r.Percent, decimal.NewFromInt(100))
		if r.Months != nil && (*r.Months < 1 || *r.Months > 120) {
			e.Add("months", "deve estar entre 1 e 120, ou nulo (sempre)")
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	return h.changeSubscription(c, caller, "subscription.discount_changed", func(tx *core.Tx, s *billing.Subscription) (map[string]any, error) {
		var percent any
		var until *time.Time
		data := map[string]any{"percent": nil}
		if !off {
			percent = *r.Percent
			data["percent"], data["months"] = core.Scaled(*r.Percent, 2), r.Months
			if r.Months != nil {
				end := tx.Now.AddDate(0, int(*r.Months), 0)
				until = &end
			}
		}
		if err := tx.X(`update public.subscription set discount_percent = $2, discount_until = $3, updated_at = $4
			where company_id = $1`, s.CompanyID, percent, until, tx.Now); err != nil {
			return nil, err
		}
		return data, h.repriced(tx, s.CompanyID)
	})
}

type creditRequest struct {
	Amount *decimal.Decimal `json:"amount"`
	Reason *string          `json:"reason"`
}

// grantCredit is POST /v1/platform/companies/{id}/credits: { amount, reason }, a credit taken
// from the next invoices (the open one at once)
func (h *handlers) grantCredit(c fiber.Ctx) error {
	caller, err := h.operator(c)
	if err != nil {
		return err
	}
	var r creditRequest
	if err := readJSON(c, &r); err != nil {
		return err
	}
	var e core.Errors
	checkMoney(&e, "amount", r.Amount, decimal.NewFromInt(100_000))
	core.Check(&e, "reason", text(r.Reason), []core.Rule{core.NotBlank, core.Max(500)})
	if err := e.Check(); err != nil {
		return err
	}
	return h.changeSubscription(c, caller, "credit.granted", func(tx *core.Tx, s *billing.Subscription) (map[string]any, error) {
		reason := strings.TrimSpace(*r.Reason)
		if err := tx.X(`insert into public.company_credit (id, company_id, amount, reason, account_id, created_at)
			values ($1, $2, $3, $4, $5, $6)`, core.NewID(), s.CompanyID, *r.Amount, reason, caller.AccountID, tx.Now); err != nil {
			return nil, err
		}
		return map[string]any{"amount": core.Scaled(*r.Amount, 2), "reason": reason}, h.repriced(tx, s.CompanyID)
	})
}
