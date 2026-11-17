package e2e_test

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"

	"decisao/internal/billing"
)

// fakeMercadoPago answers in place of Mercado Pago (MERCADOPAGO_API_URL): the payments of the
// Checkout Transparente (a card token "approved..." is approved, any other rejected; a Pix waits
// until the test approves it), the payments of other ways the test makes, and the refunds
type fakeMercadoPago struct {
	server   *httptest.Server
	mu       sync.Mutex
	created  []map[string]any
	keys     []string
	payments map[string]map[string]any
	refunds  []map[string]any
}

const mpToken, mpPublicKey, mpSecret = "TEST-token-e2e", "TEST-public-key-e2e", "segredo-do-webhook"

func newFakeMercadoPago(t *testing.T) *fakeMercadoPago {
	f := &fakeMercadoPago{payments: map[string]map[string]any{}}
	mux := http.NewServeMux()
	authorized := func(w http.ResponseWriter, r *http.Request) bool {
		if r.Header.Get("Authorization") != "Bearer "+mpToken {
			writeJSON(w, 401, `{"message":"invalid token"}`)
			return false
		}
		return true
	}
	mux.HandleFunc("POST /v1/payments", func(w http.ResponseWriter, r *http.Request) {
		if !authorized(w, r) {
			return
		}
		var body map[string]any
		decoder := json.NewDecoder(r.Body)
		decoder.UseNumber()
		decoder.Decode(&body)
		if email := fmt.Sprint(at(body, "payer.email")); strings.HasSuffix(email, ".invalid") {
			writeJSON(w, 400, `{"message":"payer.email must be a valid email","error":"bad_request","status":400}`)
			return
		}
		f.mu.Lock()
		f.created = append(f.created, body)
		f.keys = append(f.keys, r.Header.Get("X-Idempotency-Key"))
		id := fmt.Sprint(2000 + len(f.created))
		payment := map[string]any{"id": json.Number(id), "external_reference": body["external_reference"],
			"transaction_amount": body["transaction_amount"], "payment_method_id": body["payment_method_id"]}
		switch {
		case body["payment_method_id"] == "pix":
			payment["status"], payment["status_detail"], payment["payment_type_id"] = "pending", "pending_waiting_transfer", "bank_transfer"
			payment["date_of_expiration"] = body["date_of_expiration"]
			payment["point_of_interaction"] = map[string]any{"transaction_data": map[string]any{
				"qr_code": "00020126pix-" + id, "qr_code_base64": "iVBORw0KGgo=", "ticket_url": "https://mp.test/pix/" + id}}
		case strings.HasPrefix(fmt.Sprint(body["token"]), "approved"):
			payment["status"], payment["status_detail"], payment["payment_type_id"] = "approved", "accredited", "credit_card"
			payment["date_approved"] = "2026-11-16T10:00:00.000-03:00"
		default:
			payment["status"], payment["status_detail"], payment["payment_type_id"] = "rejected", "cc_rejected_insufficient_amount", "credit_card"
		}
		f.payments[id] = payment
		f.mu.Unlock()
		data, _ := json.Marshal(payment)
		writeJSON(w, 201, string(data))
	})
	mux.HandleFunc("GET /v1/payments/{id}", func(w http.ResponseWriter, r *http.Request) {
		if !authorized(w, r) {
			return
		}
		f.mu.Lock()
		payment, ok := f.payments[r.PathValue("id")]
		f.mu.Unlock()
		if !ok {
			writeJSON(w, 404, `{"message":"Payment not found"}`)
			return
		}
		data, _ := json.Marshal(payment)
		writeJSON(w, 200, string(data))
	})
	mux.HandleFunc("POST /v1/payments/{id}/refunds", func(w http.ResponseWriter, r *http.Request) {
		if !authorized(w, r) {
			return
		}
		var body map[string]any
		json.NewDecoder(r.Body).Decode(&body)
		body["payment"], body["key"] = r.PathValue("id"), r.Header.Get("X-Idempotency-Key")
		f.mu.Lock()
		f.refunds = append(f.refunds, body)
		n := len(f.refunds)
		f.mu.Unlock()
		writeJSON(w, 201, fmt.Sprintf(`{"id":%d,"status":"approved"}`, 7000+n))
	})
	f.server = httptest.NewServer(mux)
	t.Cleanup(f.server.Close)
	return f
}

// pay makes a payment of the invoice, as Mercado Pago would by another way (the panel, a
// second Pix)
func (f *fakeMercadoPago) pay(id, invoice, status, amount, method, kind string) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.payments[id] = map[string]any{"id": json.Number(id), "status": status, "external_reference": invoice,
		"transaction_amount": json.Number(amount), "payment_method_id": method, "payment_type_id": kind,
		"date_approved": "2026-11-16T10:00:00.000-03:00"}
}

// approve is the Pix paid by the bank
func (f *fakeMercadoPago) approve(id string) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.payments[id]["status"], f.payments[id]["status_detail"] = "approved", "accredited"
	f.payments[id]["date_approved"] = "2026-11-16T10:00:00.000-03:00"
}

// billingAPI is the API with the fake Mercado Pago
func billingAPI(t *testing.T) (*API, *fakeMercadoPago) {
	mp := newFakeMercadoPago(t)
	return start(t, "MERCADOPAGO_ACCESS_TOKEN", mpToken, "MERCADOPAGO_PUBLIC_KEY", mpPublicKey,
		"MERCADOPAGO_WEBHOOK_SECRET", mpSecret, "MERCADOPAGO_API_URL", mp.server.URL), mp
}

// cycle runs the job of the invoices for the company, at the clock given
func (a *API) cycle(company string, now time.Time) {
	a.t.Helper()
	if _, _, err := billing.Cycle(context.Background(), a.app, company, now); err != nil {
		a.t.Fatal(err)
	}
}

// notify posts the webhook of the payment, signed with the secret (or not)
func (a *API) notify(notification, payment, secret string) *Reply {
	a.t.Helper()
	request := "req-" + unique()
	body := rawJSON(fmt.Sprintf(`{"id":%s,"type":"payment","action":"payment.updated","data":{"id":"%s"}}`, notification, payment))
	return a.send("POST", "/v1/billing/mercadopago/webhook?data.id="+payment+"&type=payment", body, "",
		"x-request-id", request, "x-signature", billing.Sign(secret, request, payment, time.Now().Unix()))
}

func mails(t *testing.T, address, template string) int64 {
	return scalar[int64](t, "", "select count(*) from public.email_outbox where to_email = $1 and template = $2",
		strings.ToLower(address), template)
}

func instant(t *testing.T, node any, path string) time.Time {
	t.Helper()
	at, err := time.Parse(time.RFC3339Nano, s(t, node, path))
	if err != nil {
		t.Fatal(err)
	}
	return at
}

// The invoice of the first month is made 5 days before the end of the trial, due on it; then
// past due (still writes), read only after 7 days, with an e-mail at each step. A new due date
// gives the writes back; a payment by hand starts the paid month when it comes.
func TestTheInvoiceCycleOfATrial(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	o := api.signup("Loja Fatura")
	end := instant(t, api.get("/v1/billing/subscription", o).Expect(200), "trialEndsAt")
	api.cycle(o.CompanyID, time.Now())
	truth(t, size(t, api.get("/v1/billing/invoices", o).Expect(200)) == 0, "size")
	api.cycle(o.CompanyID, end.Add(-5*24*time.Hour+time.Hour))
	invoices := api.get("/v1/billing/invoices", o).Expect(200)
	truth(t, size(t, invoices) == 1, "size")
	inv := s(t, invoices, "[0].id")
	eq(t, s(t, invoices, "[0].status"), "open")
	eq(t, s(t, invoices, "[0].total"), "79.90")
	truth(t, instant(t, invoices, "[0].dueAt").Equal(end) && instant(t, invoices, "[0].periodStart").Equal(end), "due at the end")
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "openInvoice.id"), inv)
	truth(t, mails(t, o.Email, "invoice_created") == 1, "created e-mail")
	// Once per month
	api.cycle(o.CompanyID, end.Add(-4*24*time.Hour))
	truth(t, size(t, api.get("/v1/billing/invoices", o).Expect(200)) == 1, "size")
	api.cycle(o.CompanyID, end.Add(-12*time.Hour))
	truth(t, mails(t, o.Email, "invoice_due_soon") == 1, "due soon e-mail")
	api.cycle(o.CompanyID, end.Add(time.Hour))
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "status"), "past_due")
	truth(t, mails(t, o.Email, "invoice_overdue") == 1, "overdue e-mail")
	api.post("/v1/colors", M{"name": "Azul"}, o).Expect(201)
	api.cycle(o.CompanyID, end.Add(7*24*time.Hour+time.Hour))
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "status"), "read_only")
	truth(t, mails(t, o.Email, "subscription_read_only") == 1, "read only e-mail")
	api.post("/v1/colors", M{"name": "Verde"}, o).Problem(402, "subscription_read_only")
	// Without Mercado Pago, no payment
	api.get("/v1/billing/invoices/"+inv+"/checkout", o).Problem(503, "billing_unavailable")
	// A new due date in the future: writes again
	api.post("/v1/platform/invoices/"+inv+"/due-date", M{"dueAt": "2020-01-01T00:00:00Z"}, op).Invalid("dueAt")
	due := time.Now().Add(3 * 24 * time.Hour).UTC().Format(time.RFC3339)
	api.post("/v1/platform/invoices/"+inv+"/due-date", M{"dueAt": due}, op).Expect(200)
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "status"), "trialing")
	api.post("/v1/colors", M{"name": "Verde"}, o).Expect(201)
	// Paid by hand: the month starts at the end of the trial
	api.post("/v1/platform/invoices/"+inv+"/mark-paid", M{"note": ""}, op).Invalid("note")
	paid := api.post("/v1/platform/invoices/"+inv+"/mark-paid", M{"note": "Pix na conta da empresa"}, op).Expect(200)
	eq(t, s(t, paid, "status"), "paid")
	eq(t, s(t, paid, "paymentMethod"), "manual")
	api.post("/v1/platform/invoices/"+inv+"/mark-paid", M{"note": "de novo"}, op).Problem(409, "invoice_not_open")
	truth(t, mails(t, o.Email, "invoice_paid") == 1, "paid e-mail")
	api.cycle(o.CompanyID, end.Add(time.Hour))
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "active")
	truth(t, instant(t, sub, "periodStart").Equal(end), "period start")
	eqJSON(t, at(sub, "openInvoice"), "null")
	// The next month: its invoice 5 days before the period ends
	next := instant(t, sub, "periodEnd")
	api.cycle(o.CompanyID, next.Add(-5*24*time.Hour+time.Hour))
	invoices = api.get("/v1/billing/invoices", o).Expect(200)
	truth(t, size(t, invoices) == 2, "size")
	truth(t, instant(t, invoices, "[0].periodStart").Equal(next), "next period")
	eq(t, s(t, api.get("/v1/platform/audit?targetType=invoice&targetId="+inv, op).Expect(200), "[0].action"), "invoice.marked_paid")
}

// A Pix of the Checkout Transparente: its QR code (the same one while it can be paid), then
// the webhook (signed) of Mercado Pago pays the invoice and the company writes again; a card
// refused says why; the operator refunds the invoice, in parts; a second payment of a paid
// invoice is refunded at once
func TestAPaymentOfMercadoPagoPaysTheInvoice(t *testing.T) {
	api, mp := billingAPI(t)
	op, _ := api.operator()
	o := api.signup("Loja Pix")
	seller := api.member(o, "seller")
	exec(t, "", "update public.subscription set trial_ends_at = now() - interval '8 days' where company_id = $1", o.CompanyID)
	api.cycle(o.CompanyID, time.Now())
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "read_only")
	inv := s(t, sub, "openInvoice.id")
	truth(t, mails(t, o.Email, "subscription_read_only") == 1, "read only e-mail")
	api.post("/v1/colors", M{"name": "Azul"}, o).Problem(402, "subscription_read_only")
	api.get("/v1/billing/invoices", seller).Problem(403, "forbidden")
	api.get("/v1/billing/invoices/"+inv+"/checkout", seller).Problem(403, "forbidden")
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "pix"}, seller).Problem(403, "forbidden")
	// What the Payment Brick needs
	checkout := api.get("/v1/billing/invoices/"+inv+"/checkout", o).Expect(200)
	eq(t, s(t, checkout, "publicKey"), mpPublicKey)
	eq(t, s(t, checkout, "amount"), "79.90")
	eq(t, s(t, checkout, "payerEmail"), strings.ToLower(o.Email))
	eqJSON(t, at(checkout, "pending"), "null")
	// A card refused, and what is wrong in the request
	api.post("/v1/billing/invoices/"+inv+"/payments", M{}, o).Invalid("paymentMethodId")
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "visa"}, o).Invalid("token")
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "pix",
		"payer": M{"identification": M{"type": "CPF", "number": "123"}}}, o).Invalid("payer.identification.number")
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "visa", "token": "refused-token-1"}, o).
		Problem(422, "payment_rejected")
	eq(t, s(t, api.get("/v1/billing/invoices/"+inv, o).Expect(200), "status"), "open")
	// The Pix: its QR code, of the total of the invoice, made once while it can be paid
	pix := api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "pix"}, o).Expect(200)
	payment := s(t, pix, "payment.id")
	eq(t, s(t, pix, "payment.status"), "pending")
	eq(t, s(t, pix, "payment.pix.qrCode"), "00020126pix-"+payment)
	eq(t, s(t, pix, "invoice.status"), "open")
	created := mp.created[len(mp.created)-1]
	eq(t, fmt.Sprint(created["transaction_amount"]), "79.90")
	eq(t, fmt.Sprint(created["external_reference"]), inv)
	eq(t, fmt.Sprint(at(created, "payer.email")), strings.ToLower(o.Email))
	truth(t, created["date_of_expiration"] != nil, "pix expires")
	truth(t, strings.HasPrefix(mp.keys[len(mp.keys)-1], "payment-"), "idempotency key", mp.keys[len(mp.keys)-1])
	again := api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "pix"}, o).Expect(200)
	eq(t, s(t, again, "payment.id"), payment)
	truth(t, len(mp.created) == 2, "the same pix", len(mp.created))
	eq(t, s(t, api.get("/v1/billing/invoices/"+inv+"/checkout", o).Expect(200), "pending.id"), payment)
	// Not paid yet: confirm reads it, nothing changes
	eq(t, s(t, api.post("/v1/billing/invoices/"+inv+"/confirm", M{"paymentId": payment}, o).Expect(200), "status"), "open")
	// Paid: the webhook, signed, read from Mercado Pago, once
	mp.approve(payment)
	api.notify("501", payment, "outro segredo").Problem(401, "invalid_signature")
	api.notify("501", payment, mpSecret).Expect(200)
	api.notify("501", payment, mpSecret).Expect(200)
	truth(t, scalar[int64](t, "", "select count(*) from public.payment_event where external_id = '501'") == 1, "one event")
	paid := api.get("/v1/billing/invoices/"+inv, o).Expect(200)
	eq(t, s(t, paid, "status"), "paid")
	eq(t, s(t, paid, "paymentMethod"), "pix")
	eq(t, s(t, paid, "paymentId"), payment)
	sub = api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "active")
	truth(t, sub != nil && at(sub, "lastPaidAt") != nil, "last paid")
	api.post("/v1/colors", M{"name": "Azul"}, o).Expect(201)
	truth(t, mails(t, o.Email, "invoice_paid") == 1, "paid e-mail")
	api.get("/v1/billing/invoices/"+inv+"/checkout", o).Problem(409, "invoice_not_open")
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "pix"}, o).Problem(409, "invoice_not_open")
	// Another invoice's payment does not confirm this one
	mp.pay("1002", "01a1f000-0000-7000-8000-00000000abcd", "approved", "10.00", "visa", "credit_card")
	api.post("/v1/billing/invoices/"+inv+"/confirm", M{"paymentId": "1002"}, o).Invalid("paymentId")
	api.post("/v1/billing/invoices/"+inv+"/confirm", M{"paymentId": payment}, o).Expect(200)
	// Refunds: a part, then the rest, by Mercado Pago
	api.post("/v1/platform/invoices/"+inv+"/refund", M{"amount": "100.00", "reason": "Demais"}, op).Invalid("amount")
	part := api.post("/v1/platform/invoices/"+inv+"/refund", M{"amount": "30.00", "reason": "Cobrança em dobro"}, op).Expect(200)
	eq(t, s(t, part, "status"), "paid")
	eq(t, s(t, part, "refunded"), "30.00")
	eq(t, s(t, part, "refundable"), "49.90")
	eq(t, s(t, part, "refunds[0].mercadoPagoRefundId"), "7001")
	rest := api.post("/v1/platform/invoices/"+inv+"/refund", M{"reason": "Cancelou o plano"}, op).Expect(200)
	eq(t, s(t, rest, "status"), "refunded")
	truth(t, size(t, at(rest, "refunds")) == 2, "size")
	truth(t, len(mp.refunds) == 2, "two refunds")
	eq(t, fmt.Sprint(mp.refunds[0]["amount"]), "30")
	eq(t, fmt.Sprint(mp.refunds[1]["amount"]), "49.9")
	api.post("/v1/platform/invoices/"+inv+"/refund", M{"reason": "De novo"}, op).Problem(409, "invoice_not_paid")
	list := api.get("/v1/platform/invoices?companyId="+o.CompanyID, op).Expect(200)
	eq(t, s(t, list, "[0].status"), "refunded")
	eq(t, s(t, api.get("/v1/platform/audit?targetType=invoice&targetId="+inv, op).Expect(200), "[0].action"), "invoice.refunded")
	// A second payment of an invoice no longer open goes back whole
	mp.pay("1003", inv, "approved", "79.90", "pix", "bank_transfer")
	api.notify("502", "1003", mpSecret).Expect(200)
	truth(t, len(mp.refunds) == 3, "duplicate refunded", len(mp.refunds))
	eq(t, fmt.Sprint(mp.refunds[2]["payment"]), "1003")
	eq(t, fmt.Sprint(mp.refunds[2]["key"]), "duplicate-1003")
	eq(t, s(t, api.get("/v1/billing/invoices/"+inv, o).Expect(200), "paymentId"), payment)
}

// A card approved pays the invoice at once, in one installment, with the token of the Brick
func TestACardPaysTheInvoiceAtOnce(t *testing.T) {
	api, mp := billingAPI(t)
	o := api.signup("Loja Cartao")
	exec(t, "", "update public.subscription set trial_ends_at = now() - interval '1 day' where company_id = $1", o.CompanyID)
	api.cycle(o.CompanyID, time.Now())
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "past_due")
	inv := s(t, sub, "openInvoice.id")
	// What Mercado Pago does not take is not a failure to try again
	api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "master", "token": "approved-token-0",
		"payer": M{"email": "dono@loja.invalid"}}, o).Problem(422, "payment_rejected")
	paid := api.post("/v1/billing/invoices/"+inv+"/payments", M{"paymentMethodId": "master", "token": "approved-token-1",
		"issuerId": "25", "payer": M{"email": "financeiro@loja.test", "identification": M{"type": "CPF", "number": "123.456.789-09"}}}, o).Expect(200)
	eq(t, s(t, paid, "payment.status"), "approved")
	eqJSON(t, at(paid, "payment.pix"), "null")
	eq(t, s(t, paid, "invoice.status"), "paid")
	eq(t, s(t, paid, "invoice.paymentMethod"), "credit_card")
	created := mp.created[len(mp.created)-1]
	eq(t, fmt.Sprint(created["token"]), "approved-token-1")
	eq(t, fmt.Sprint(created["installments"]), "1")
	eq(t, fmt.Sprint(created["issuer_id"]), "25")
	eq(t, fmt.Sprint(at(created, "payer.email")), "financeiro@loja.test")
	eq(t, fmt.Sprint(at(created, "payer.identification.number")), "12345678909")
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "status"), "active")
}

// The discount of the operator and the credits price the open invoice; credits that cover it
// pay it
func TestDiscountsAndCreditsPriceTheInvoice(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	o := api.signup("Loja Desconto")
	end := instant(t, api.get("/v1/billing/subscription", o).Expect(200), "trialEndsAt")
	api.cycle(o.CompanyID, end.Add(-4*24*time.Hour))
	inv := s(t, api.get("/v1/billing/invoices", o).Expect(200), "[0].id")
	base := "/v1/platform/companies/" + o.CompanyID
	api.put(base+"/subscription/discount", M{"percent": "150", "months": 1}, op).Invalid("percent")
	api.put(base+"/subscription/discount", M{"percent": "50", "months": 0}, op).Invalid("months")
	detail := api.put(base+"/subscription/discount", M{"percent": "50", "months": 2}, op).Expect(200)
	eq(t, s(t, detail, "subscription.discountPercent"), "50.00")
	invoice := api.get("/v1/billing/invoices/"+inv, o).Expect(200)
	eq(t, s(t, invoice, "discount"), "39.95")
	eq(t, s(t, invoice, "total"), "39.95")
	api.post(base+"/credits", M{"amount": "-1", "reason": "x"}, op).Invalid("amount")
	api.post(base+"/credits", M{"amount": "20", "reason": ""}, op).Invalid("reason")
	api.post(base+"/credits", M{"amount": "20", "reason": "Indisponibilidade em novembro"}, op).Expect(200)
	invoice = api.get("/v1/billing/invoices/"+inv, o).Expect(200)
	eq(t, s(t, invoice, "creditApplied"), "20.00")
	eq(t, s(t, invoice, "total"), "19.95")
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "credit"), "0.00")
	// Enough credit pays the invoice; what is left stays for the next ones
	detail = api.post(base+"/credits", M{"amount": "100", "reason": "Indicação"}, op).Expect(200)
	eq(t, s(t, detail, "subscription.credit"), "80.05")
	invoice = api.get("/v1/billing/invoices/"+inv, o).Expect(200)
	eq(t, s(t, invoice, "status"), "paid")
	eq(t, s(t, invoice, "paymentMethod"), "credit")
	eq(t, s(t, invoice, "total"), "0.00")
	// Taking the discount away does not touch a paid invoice
	eqJSON(t, at(api.put(base+"/subscription/discount", M{"percent": nil}, op).Expect(200), "subscription.discountPercent"), "null")
	eq(t, s(t, api.get("/v1/billing/invoices/"+inv, o).Expect(200), "total"), "0.00")
}

// A trial extended drops the invoice of its old end; the job makes the one of the new end
func TestExtendingTheTrialVoidsItsInvoice(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	o := api.signup("Loja Prorroga")
	exec(t, "", "update public.subscription set trial_ends_at = now() - interval '2 days' where company_id = $1", o.CompanyID)
	api.cycle(o.CompanyID, time.Now())
	eq(t, s(t, api.get("/v1/billing/subscription", o).Expect(200), "status"), "past_due")
	old := s(t, api.get("/v1/billing/invoices", o).Expect(200), "[0].id")
	future := time.Now().Add(20 * 24 * time.Hour).UTC().Truncate(time.Second)
	api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/trial", M{"trialEndsAt": future.Format(time.RFC3339)}, op).Expect(200)
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eq(t, s(t, sub, "status"), "trialing")
	eqJSON(t, at(sub, "openInvoice"), "null")
	truth(t, size(t, api.get("/v1/billing/invoices", o).Expect(200)) == 0, "size")
	eq(t, s(t, api.get("/v1/platform/invoices/"+old, op).Expect(200), "status"), "void")
	api.cycle(o.CompanyID, future.Add(-24*time.Hour))
	invoices := api.get("/v1/billing/invoices", o).Expect(200)
	truth(t, size(t, invoices) == 1, "size")
	truth(t, instant(t, invoices, "[0].dueAt").Equal(future), "due at the new end")
	// Paid once, the trial is over
	api.post("/v1/platform/invoices/"+s(t, invoices, "[0].id")+"/mark-paid", M{"note": "Boleto"}, op).Expect(200)
	api.cycle(o.CompanyID, future.Add(time.Hour))
	api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/trial", M{"trialEndsAt": future.Add(48 * time.Hour).Format(time.RFC3339)}, op).
		Problem(409, "not_trialing")
}

// Without the token of Mercado Pago, its webhook is off too
func TestTheWebhookNeedsMercadoPago(t *testing.T) {
	api := start(t)
	api.notify("1", "1", "x").Problem(503, "billing_unavailable")
}
