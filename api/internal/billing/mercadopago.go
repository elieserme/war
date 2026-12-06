package billing

import (
	"bytes"
	"context"
	"crypto/hmac"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"time"

	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// MercadoPago is the client of the API of Mercado Pago (10 §3.4): the payments of the Checkout
// Transparente (card and Pix) and their refunds. Every write carries X-Idempotency-Key.
type MercadoPago struct {
	base, token string
	http        *http.Client
}

// NewMercadoPago is the client of the settings, or nil when the payments are off (no token)
func NewMercadoPago(s *core.Settings) *MercadoPago {
	if s.MercadoPagoAccessToken == "" {
		return nil
	}
	return &MercadoPago{base: s.MercadoPagoAPIURL, token: s.MercadoPagoAccessToken, http: &http.Client{Timeout: 20 * time.Second}}
}

// Unavailable is 503 billing_unavailable: the payments are off
func Unavailable() error {
	return core.NewProblem(http.StatusServiceUnavailable, "billing_unavailable", "Pagamento indisponível",
		"O pagamento on-line não está disponível no momento. Fale com o suporte.")
}

func providerError(err error) error {
	slog.Warn("mercadopago request failed", "err", err)
	return core.NewProblem(http.StatusBadGateway, "payment_provider_error", "Falha no Mercado Pago",
		"O Mercado Pago não respondeu como esperado. Tente de novo em instantes.")
}

// providerResponse is an answer of Mercado Pago other than 2xx
type providerResponse struct {
	status int
	err    error
}

func (e *providerResponse) Error() string { return e.err.Error() }

func (m *MercadoPago) do(ctx context.Context, method, path, key string, body, out any) error {
	var reader io.Reader
	if body != nil {
		data, err := json.Marshal(body)
		if err != nil {
			return err
		}
		reader = bytes.NewReader(data)
	}
	request, err := http.NewRequestWithContext(ctx, method, m.base+path, reader)
	if err != nil {
		return err
	}
	request.Header.Set("Authorization", "Bearer "+m.token)
	request.Header.Set("Accept", "application/json")
	if body != nil {
		request.Header.Set("Content-Type", "application/json")
	}
	if key != "" {
		request.Header.Set("X-Idempotency-Key", key)
	}
	response, err := m.http.Do(request)
	if err != nil {
		return err
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, 1<<20))
	if err != nil {
		return err
	}
	if response.StatusCode >= 300 {
		text := strings.TrimSpace(string(data))
		if len(text) > 300 {
			text = text[:300]
		}
		return &providerResponse{status: response.StatusCode, err: fmt.Errorf("%s %s: %d %s", method, path, response.StatusCode, text)}
	}
	if out == nil {
		return nil
	}
	return json.Unmarshal(data, out)
}

// Payment is a payment of Mercado Pago, as the invoices need it
type Payment struct {
	ID                json.Number     `json:"id"`
	Status            string          `json:"status"`
	StatusDetail      string          `json:"status_detail"`
	ExternalReference string          `json:"external_reference"`
	TransactionAmount decimal.Decimal `json:"transaction_amount"`
	PaymentTypeID     string          `json:"payment_type_id"`
	PaymentMethodID   string          `json:"payment_method_id"`
	DateApproved      *time.Time      `json:"date_approved"`
	DateOfExpiration  *time.Time      `json:"date_of_expiration"`
	// The QR code of a Pix (bank_transfer): the code to copy, its image (PNG, base64) and the page
	PointOfInteraction struct {
		TransactionData struct {
			QRCode       string `json:"qr_code"`
			QRCodeBase64 string `json:"qr_code_base64"`
			TicketURL    string `json:"ticket_url"`
		} `json:"transaction_data"`
	} `json:"point_of_interaction"`
}

// Waiting is a payment not decided yet: a Pix not paid, a card in review
func (p *Payment) Waiting() bool {
	return p.Status == "pending" || p.Status == "in_process" || p.Status == "authorized"
}

// PaymentRequest is what the Payment Brick of the frontend collects: the card token (made by
// Mercado Pago in the browser; the card itself never reaches the API) or "pix", and the payer
type PaymentRequest struct {
	PaymentMethodID string
	Token           string
	IssuerID        string
	Email           string
	DocumentType    string
	DocumentNumber  string
}

// CreatePayment charges the open invoice: its total, never an amount of the client, in one
// installment; a Pix expires in PixMinutes
func (m *MercadoPago) CreatePayment(ctx context.Context, s *core.Settings, inv *Invoice, r PaymentRequest, key string) (*Payment, error) {
	payer := map[string]any{"email": r.Email}
	if r.DocumentNumber != "" {
		payer["identification"] = map[string]string{"type": r.DocumentType, "number": r.DocumentNumber}
	}
	body := map[string]any{
		"transaction_amount":   json.Number(inv.Total.StringFixed(2)),
		"description":          fmt.Sprintf("Plano %s — fatura %d (%s a %s)", inv.PlanName, inv.Number, day(inv.PeriodStart), day(inv.PeriodEnd)),
		"external_reference":   inv.ID.String(),
		"payment_method_id":    r.PaymentMethodID,
		"payer":                payer,
		"statement_descriptor": "DECISAO",
		"metadata":             map[string]any{"company_id": inv.CompanyID, "invoice_number": inv.Number},
	}
	if r.PaymentMethodID == "pix" {
		body["date_of_expiration"] = core.Now().Add(PixMinutes * time.Minute).Format("2006-01-02T15:04:05.000-07:00")
	} else {
		body["token"], body["installments"] = r.Token, 1
		if r.IssuerID != "" {
			body["issuer_id"] = json.Number(r.IssuerID)
		}
	}
	if s.MercadoPagoNotificationURL != "" {
		body["notification_url"] = s.MercadoPagoNotificationURL
	}
	var p Payment
	if err := m.do(ctx, http.MethodPost, "/v1/payments", key, body, &p); err != nil {
		// 400: the data of the payment (the e-mail, the document, the token of the card), not a
		// failure of Mercado Pago to try again
		if response, ok := err.(*providerResponse); ok && response.status == http.StatusBadRequest {
			slog.Warn("mercadopago payment rejected", "err", err)
			return nil, core.NewProblem(http.StatusUnprocessableEntity, "payment_rejected", "Pagamento recusado",
				"O Mercado Pago não aceitou os dados do pagamento. Confira o e-mail, o CPF ou CNPJ e o cartão.")
		}
		return nil, providerError(err)
	}
	if p.ID == "" {
		return nil, providerError(fmt.Errorf("payment without id"))
	}
	return &p, nil
}

// PixMinutes is how long a Pix of an invoice can be paid
const PixMinutes = 30

// Method is how the payment was made, as the invoices say it
func (p *Payment) Method() string {
	switch {
	case p.PaymentMethodID == "pix" || p.PaymentTypeID == "bank_transfer":
		return "pix"
	case p.PaymentTypeID == "ticket":
		return "boleto"
	case p.PaymentTypeID != "":
		return p.PaymentTypeID
	}
	return "mercadopago"
}

// GetPayment reads the payment (what a webhook only announces)
func (m *MercadoPago) GetPayment(ctx context.Context, id string) (*Payment, error) {
	var p Payment
	if err := m.do(ctx, http.MethodGet, "/v1/payments/"+url.PathEscape(id), "", nil, &p); err != nil {
		return nil, providerError(err)
	}
	return &p, nil
}

// Refund is a refund of a payment
type Refund struct {
	ID     json.Number     `json:"id"`
	Amount decimal.Decimal `json:"amount"`
	Status string          `json:"status"`
}

// RefundPayment refunds the payment: all of it (amount nil) or a part
func (m *MercadoPago) RefundPayment(ctx context.Context, payment string, amount *decimal.Decimal, key string) (*Refund, error) {
	body := map[string]any{}
	if amount != nil {
		body["amount"] = json.Number(amount.StringFixed(2))
	}
	var r Refund
	if err := m.do(ctx, http.MethodPost, "/v1/payments/"+url.PathEscape(payment)+"/refunds", key, body, &r); err != nil {
		return nil, providerError(err)
	}
	return &r, nil
}

// WebhookTolerance is the maximum age/skew accepted for x-signature timestamps.
const WebhookTolerance = 5 * time.Minute

// SignatureValid checks the x-signature of a webhook (ts=...,v1=...): the HMAC-SHA256, with the
// secret, of "id:{data.id};request-id:{x-request-id};ts:{ts};", leaving out what is missing,
// and ensures ts is within WebhookTolerance of now.
func SignatureValid(secret, signature, requestID, dataID string) bool {
	if secret == "" {
		return false
	}
	var ts, v1 string
	for _, part := range strings.Split(signature, ",") {
		key, value, _ := strings.Cut(strings.TrimSpace(part), "=")
		switch key {
		case "ts":
			ts = value
		case "v1":
			v1 = value
		}
	}
	if ts == "" || v1 == "" {
		return false
	}
	n, err := strconv.ParseInt(ts, 10, 64)
	if err != nil {
		return false
	}
	var at time.Time
	if n > 1e12 {
		at = time.UnixMilli(n)
	} else {
		at = time.Unix(n, 0)
	}
	delta := core.Now().Sub(at)
	if delta < -WebhookTolerance || delta > WebhookTolerance {
		return false
	}
	var manifest strings.Builder
	if dataID != "" {
		manifest.WriteString("id:" + strings.ToLower(dataID) + ";")
	}
	if requestID != "" {
		manifest.WriteString("request-id:" + requestID + ";")
	}
	manifest.WriteString("ts:" + ts + ";")
	mac := hmac.New(sha256.New, []byte(secret))
	mac.Write([]byte(manifest.String()))
	expected := hex.EncodeToString(mac.Sum(nil))
	return hmac.Equal([]byte(expected), []byte(strings.ToLower(v1)))
}

// Sign is the x-signature of SignatureValid (for the tests and the fake server)
func Sign(secret, requestID, dataID string, ts int64) string {
	manifest := fmt.Sprintf("id:%s;request-id:%s;ts:%d;", strings.ToLower(dataID), requestID, ts)
	mac := hmac.New(sha256.New, []byte(secret))
	mac.Write([]byte(manifest))
	return fmt.Sprintf("ts=%d,v1=%s", ts, hex.EncodeToString(mac.Sum(nil)))
}
