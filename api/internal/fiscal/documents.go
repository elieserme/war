package fiscal

import (
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"log/slog"
	"net/http"
	"strings"
	"sync"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The documents (11 §4): an NFS-e of a service order or an NF-e of a sale (nfe.go) is kept as
// pending, sent to the ACBr API with its id as the referencia, and followed (by the request
// itself, then by the job) until it is authorized, rejected, denied or an error. Authorized,
// its XML goes to the storage.

// Statuses of a fiscal document
const (
	Pending    = "pending"
	Authorized = "authorized"
	Rejected   = "rejected"
	Failed     = "error"
	Cancelling = "cancelling"
	Cancelled  = "cancelled"
	// Denied is an NF-e the SEFAZ denied (denegada): its number is used, and the sale can have another
	Denied = "denied"
)

// DocumentsLock is the advisory lock of the job of the documents
const DocumentsLock = 1_006

// clients is the ACBr client of each app: the routes and the job share its token
var clients sync.Map // *core.App -> *ACBr (nil when the emission is off)

func clientOf(app *core.App) *ACBr {
	if v, ok := clients.Load(app); ok {
		return v.(*ACBr)
	}
	v, _ := clients.LoadOrStore(app, NewACBr(app.Settings, app.DB, app.Sealer))
	return v.(*ACBr)
}

// documentRoutes adds the issue on the service order and /v1/fiscal-documents
func documentRoutes(h *handlers, e *core.Router) {
	so := e.Group("/v1/service-orders")
	so.POST("/:id/nfse", h.issueNFSe)
	so.POST("/:id/nfe", func(c fiber.Ctx) error { return h.issueNFe(c, "service_order") })
	sales := e.Group("/v1/sales-orders")
	sales.POST("/:id/nfe", func(c fiber.Ctx) error { return h.issueNFe(c, "sales_order") })
	sales.POST("/:id/nfce", h.issueNFCe)
	g := e.Group("/v1/fiscal-documents")
	g.GET("", h.listDocuments)
	g.GET("/:id", h.getDocument)
	g.POST("/:id/refresh", h.refreshDocument)
	g.POST("/:id/cancel", h.cancelDocument)
	g.POST("/:id/email", h.emailDocument)
	g.GET("/:id/pdf", func(c fiber.Ctx) error { return h.documentFile(c, "pdf") })
	g.GET("/:id/xml", func(c fiber.Ctx) error { return h.documentFile(c, "xml") })
}

// ---- the row

type document struct {
	Tenant           string
	ID               uuid.UUID
	Kind             string
	Environment      string
	SourceType       string
	SourceID         uuid.UUID
	SourceCode       string
	Status           string
	ACBrID           *string
	Series           *string
	Number           *string
	AccessKey        *string
	VerificationCode *string
	LinkURL          *string
	// QRCode and ConsultURL are the ones of an NFC-e (infNFeSupl), read from its XML: the
	// coupon prints them
	QRCode, ConsultURL *string
	// Contingency is the one of an NFC-e issued off-line by a PDV (11 §14.6), or nil
	Contingency     *contingency
	CustomerName    *string
	Amount          decimal.Decimal
	Request         json.RawMessage
	Messages        []Message
	IssuedAt        *time.Time
	AuthorizedAt    *time.Time
	XMLPath         *string
	PDFPath         *string
	CancelReason    *string
	CancelRequested *time.Time
	CancelledAt     *time.Time
	CreatedAt       time.Time
	CreatedBy       *uuid.UUID
	// Platform is a NFS-e of decisao.net (platform_fiscal_document): Tenant is the company it
	// was issued to, the source its invoice
	Platform bool
}

// table is where the document is, and the column of its company
func (d *document) table() (string, string) {
	if d.Platform {
		return "platform_fiscal_document", "company_id"
	}
	return "fiscal_document", "tenant_id"
}

const documentColumns = `tenant_id, id, kind, environment, source_type, source_id, source_code, status, acbr_id, series,
	number, access_key, verification_code, link_url, customer_name, amount, request, messages, issued_at, authorized_at,
	xml_path, pdf_path, cancel_reason, cancel_requested_at, cancelled_at, created_at, created_by, qr_code, consult_url,
	contingency`

func scanDocument(row pgx.Row) (*document, error) {
	var d document
	var messages []byte
	err := row.Scan(&d.Tenant, &d.ID, &d.Kind, &d.Environment, &d.SourceType, &d.SourceID, &d.SourceCode, &d.Status,
		&d.ACBrID, &d.Series, &d.Number, &d.AccessKey, &d.VerificationCode, &d.LinkURL, &d.CustomerName, &d.Amount,
		&d.Request, &messages, &d.IssuedAt, &d.AuthorizedAt, &d.XMLPath, &d.PDFPath, &d.CancelReason, &d.CancelRequested,
		&d.CancelledAt, &d.CreatedAt, &d.CreatedBy, &d.QRCode, &d.ConsultURL, &d.Contingency)
	if err != nil {
		return nil, err
	}
	if err := json.Unmarshal(messages, &d.Messages); err != nil {
		return nil, err
	}
	return &d, nil
}

// platformDocumentColumns are documentColumns of platform_fiscal_document
const platformDocumentColumns = `company_id, id, kind, environment, 'invoice', invoice_id, invoice_number::text, status, acbr_id,
	series, number, access_key, verification_code, link_url, customer_name, amount, request, messages, issued_at,
	authorized_at, xml_path, pdf_path, cancel_reason, cancel_requested_at, cancelled_at, created_at, created_by,
	null::varchar, null::varchar, null::jsonb`

// loadPlatformDocument is a NFS-e of decisao.net (of the company, when given)
func loadPlatformDocument(ctx context.Context, q core.Querier, company string, id uuid.UUID, lock bool) (*document, error) {
	sql := "select " + platformDocumentColumns + " from platform_fiscal_document where id = $1 and ($2 = '' or company_id = $2)"
	if lock {
		sql += " for update"
	}
	d, err := scanDocument(q.QueryRow(ctx, sql, id, company))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	d.Platform = true
	return d, nil
}

func loadDocument(ctx context.Context, q core.Querier, tenant string, id uuid.UUID, lock bool) (*document, error) {
	sql := "select " + documentColumns + " from fiscal_document where tenant_id = $1 and id = $2"
	if lock {
		sql += " for update"
	}
	d, err := scanDocument(q.QueryRow(ctx, sql, tenant, id))
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	return d, core.DBErr(err)
}

// store writes what changes of a document after an answer of the ACBr API
func store(tx *core.Tx, d *document, next *time.Time) error {
	messages, err := json.Marshal(d.Messages)
	if err != nil {
		return err
	}
	table, owner := d.table()
	args := []any{d.Tenant, d.ID, d.Status, d.ACBrID, d.Series, d.Number, d.VerificationCode, d.LinkURL, messages, d.IssuedAt,
		d.AuthorizedAt, d.XMLPath, d.PDFPath, d.CancelReason, d.CancelRequested, d.CancelledAt, next, tx.Now, tx.Actor,
		d.AccessKey}
	extra := ""
	if !d.Platform {
		extra, args = ", qr_code = $21, consult_url = $22", append(args, d.QRCode, d.ConsultURL)
	}
	return tx.X(`update `+table+` set status = $3, acbr_id = $4, series = $5, number = $6, verification_code = $7,
		link_url = $8, messages = $9, issued_at = $10, authorized_at = $11, xml_path = $12, pdf_path = $13,
		cancel_reason = $14, cancel_requested_at = $15, cancelled_at = $16, next_check_at = $17, updated_at = $18,
		updated_by = $19, access_key = $20`+extra+` where `+owner+` = $1 and id = $2`, args...)
}

func (d *document) view() *core.Object {
	messages := d.Messages
	if messages == nil {
		messages = []Message{}
	}
	list := make([]any, len(messages))
	for i, m := range messages {
		list[i] = core.Obj("code", m.Code, "description", m.Description, "correction", nonEmpty(m.Correction))
	}
	return core.Obj("id", d.ID, "kind", d.Kind, "environment", d.Environment, "sourceType", d.SourceType,
		"sourceId", d.SourceID, "sourceCode", d.SourceCode, "status", d.Status, "series", d.Series, "number", d.Number,
		"accessKey", d.AccessKey, "verificationCode", d.VerificationCode, "linkUrl", d.LinkURL,
		"qrCode", d.QRCode, "consultUrl", d.ConsultURL, "contingency", d.Contingency != nil,
		"customerName", d.CustomerName, "amount", d.Amount.StringFixed(2), "messages", list, "issuedAt", d.IssuedAt,
		"authorizedAt", d.AuthorizedAt, "cancelReason", d.CancelReason, "cancelledAt", d.CancelledAt,
		"createdAt", d.CreatedAt)
}

func nonEmpty(s string) *string {
	if s == "" {
		return nil
	}
	return &s
}

// ---- the DPS of a service order (11 §6)

type serviceLine struct {
	Description string
	Quantity    decimal.Decimal
	Gross       decimal.Decimal
	Discount    decimal.Decimal
	Code        *string
}

// orderNFSe is the service order as the NFS-e needs it
type orderNFSe struct {
	ID, Code, Status       string
	CompletedAt            *time.Time
	Products, Services     decimal.Decimal
	Discount               decimal.Decimal
	Lines                  []serviceLine
	Equipment              string
	CustomerType           string
	CustomerDocument       *string
	CustomerName           string
	CustomerEmail          *string
	CustomerPhone          *string
	CustomerIM             *string
	Street, Number, Compl  *string
	District, ZipCode, IBG *string
}

func loadOrderNFSe(ctx context.Context, q core.Querier, tenant string, id uuid.UUID) (*orderNFSe, error) {
	var o orderNFSe
	var customer uuid.UUID
	err := q.QueryRow(ctx, `select id::text, code, status, completed_at, subtotal_products, subtotal_services, discount_amount,
		customer_id from service_order where tenant_id = $1 and id = $2`, tenant, id).
		Scan(&o.ID, &o.Code, &o.Status, &o.CompletedAt, &o.Products, &o.Services, &o.Discount, &customer)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	rows, err := q.Query(ctx, `select i.description, i.quantity, round(i.quantity * i.unit_price, 2), i.discount_amount,
		coalesce(i.service_code, p.service_code)
		from service_order_item i join product p on p.tenant_id = i.tenant_id and p.id = i.product_id
		where i.tenant_id = $1 and i.service_order_id = $2 and i.kind = 'service' order by i.line`, tenant, id)
	if err != nil {
		return nil, core.DBErr(err)
	}
	o.Lines, err = pgx.CollectRows(rows, func(row pgx.CollectableRow) (serviceLine, error) {
		var l serviceLine
		return l, row.Scan(&l.Description, &l.Quantity, &l.Gross, &l.Discount, &l.Code)
	})
	if err != nil {
		return nil, core.DBErr(err)
	}
	var kind string
	var brand, model, serial *string
	err = q.QueryRow(ctx, `select equipment_type, brand, model, serial_number from service_order_equipment
		where tenant_id = $1 and service_order_id = $2 order by created_at, id limit 1`, tenant, id).Scan(&kind, &brand, &model, &serial)
	switch {
	case err == nil:
		parts := []string{kind}
		for _, p := range []*string{brand, model} {
			if str(p) != "" {
				parts = append(parts, str(p))
			}
		}
		o.Equipment = strings.Join(parts, " ")
		if str(serial) != "" {
			o.Equipment += ", série " + str(serial)
		}
	case !core.IsNoRows(err):
		return nil, core.DBErr(err)
	}
	err = q.QueryRow(ctx, `select person_type, document, name, email, phone, municipal_registration from partner
		where tenant_id = $1 and id = $2`, tenant, customer).
		Scan(&o.CustomerType, &o.CustomerDocument, &o.CustomerName, &o.CustomerEmail, &o.CustomerPhone, &o.CustomerIM)
	if err != nil {
		return nil, core.DBErr(err)
	}
	err = q.QueryRow(ctx, `select street, number, complement, district, zip_code, city_ibge_code from partner_address
		where tenant_id = $1 and partner_id = $2 and country = 'BR'
		order by is_default desc, (kind = 'billing') desc, (kind = 'main') desc, created_at limit 1`, tenant, customer).
		Scan(&o.Street, &o.Number, &o.Compl, &o.District, &o.ZipCode, &o.IBG)
	if err != nil && !core.IsNoRows(err) {
		return nil, core.DBErr(err)
	}
	return &o, nil
}

// serviceCode is the cTribNac of the services: the one of their service_code (6 digits) when
// they agree, or the default of the settings
func serviceCode(o *orderNFSe, s *settings) (string, error) {
	code := ""
	for _, l := range o.Lines {
		c := digits.ReplaceAllString(str(l.Code), "")
		if len(c) != 6 {
			continue
		}
		if code != "" && c != code {
			return "", core.NewProblem(http.StatusUnprocessableEntity, "fiscal_mixed_services", "Serviços de códigos diferentes",
				"Os serviços da OS têm códigos de tributação diferentes, e uma NFS-e tem um só. Separe-os em ordens de serviço diferentes.")
		}
		code = c
	}
	if code == "" {
		code = str(s.NFSeNationalCode)
	}
	return code, nil
}

func money(d decimal.Decimal) json.Number { return json.Number(d.StringFixed(2)) }

// dps is the body of POST /nfse/dps: the services of the order, its discount in proportion,
// the customer as the tomador (none for a person without CPF)
func dps(id uuid.UUID, co *company, s *settings, o *orderNFSe, code string, now time.Time) (map[string]any, decimal.Decimal, error) {
	gross, discount := decimal.Zero, decimal.Zero
	var lines []string
	for _, l := range o.Lines {
		gross = gross.Add(l.Gross)
		discount = discount.Add(l.Discount)
		lines = append(lines, fmt.Sprintf("%s x %s", l.Quantity.Truncate(4).String(), l.Description))
	}
	// The discount of the order falls on the services in proportion to them
	if all := o.Products.Add(o.Services); o.Discount.IsPositive() && all.IsPositive() {
		discount = discount.Add(o.Discount.Mul(o.Services).Div(all).Round(2))
	}
	amount := gross.Sub(discount)
	if !amount.IsPositive() {
		return nil, amount, core.NewProblem(http.StatusUnprocessableEntity, "fiscal_no_services", "Sem serviços",
			"A OS não tem serviços com valor: a NFS-e é dos serviços (as peças vão na NF-e).")
	}
	description := "OS " + o.Code + "\n" + strings.Join(lines, "\n")
	if o.Equipment != "" {
		description += "\nEquipamento: " + o.Equipment
	}
	description = limit(description, 2000)
	completed := now
	if o.CompletedAt != nil {
		completed = *o.CompletedAt
	}
	tribMun := map[string]any{"tribISSQN": 1, "tpRetISSQN": 1}
	if s.NFSeISSRate != nil {
		tribMun["pAliq"] = json.Number(s.NFSeISSRate.String())
	}
	valores := map[string]any{
		"vServPrest": map[string]any{"vServ": money(gross)},
		"trib":       map[string]any{"tribMun": tribMun, "totTrib": map[string]any{"indTotTrib": 0}},
	}
	if discount.IsPositive() {
		valores["vDescCondIncond"] = map[string]any{"vDescIncond": money(discount)}
	}
	cServ := map[string]any{"cTribNac": code, "xDescServ": description}
	if s.NFSeMunicipalCode != nil {
		cServ["cTribMun"] = *s.NFSeMunicipalCode
	}
	prest := map[string]any{"CNPJ": co.ID}
	if s.NFSeSpecialRegime != 0 {
		prest["regTrib"] = map[string]any{"regEspTrib": s.NFSeSpecialRegime}
	}
	inf := map[string]any{
		"dhEmi":   now.In(brt).Format("2006-01-02T15:04:05-07:00"),
		"dCompet": completed.In(brt).Format("2006-01-02"),
		"prest":   prest,
		"serv": map[string]any{
			"locPrest":  map[string]any{"cLocPrestacao": str(co.CityIbgeCode)},
			"cServ":     cServ,
			"infoCompl": map[string]any{"xPed": o.Code},
		},
		"valores": valores,
	}
	if toma, err := tomador(o); err != nil {
		return nil, amount, err
	} else if toma != nil {
		inf["toma"] = toma
	}
	provider := "padrao"
	if p := strings.ToLower(str(s.NFSeProvider)); p == "nacional" || p == "padraonacional" {
		provider = "nacional"
	}
	return map[string]any{"provedor": provider, "ambiente": s.NFSeEnvironment, "referencia": id.String(), "infDPS": inf},
		amount, nil
}

// tomador is the customer of the order: CPF or CNPJ, name and address; nil for a person
// without CPF (the prefecture takes the nota without a tomador)
func tomador(o *orderNFSe) (map[string]any, error) {
	document := notCNPJ.ReplaceAllString(strings.ToUpper(str(o.CustomerDocument)), "")
	if document == "" {
		if o.CustomerType == "company" {
			return nil, core.NewProblem(http.StatusUnprocessableEntity, "fiscal_customer_document", "Cliente sem CNPJ",
				"Informe o CNPJ do cliente no cadastro para emitir a NFS-e.")
		}
		return nil, nil
	}
	toma := map[string]any{"xNome": limit(o.CustomerName, 300)}
	if len(document) == 11 {
		toma["CPF"] = document
	} else {
		toma["CNPJ"] = document
	}
	if email := strings.TrimSpace(str(o.CustomerEmail)); email != "" && core.Length(email) <= 80 {
		toma["email"] = email
	}
	if phone := digits.ReplaceAllString(str(o.CustomerPhone), ""); len(phone) >= 10 {
		toma["fone"] = phone
	}
	if im := strings.TrimSpace(str(o.CustomerIM)); im != "" && core.Length(im) <= 15 {
		toma["IM"] = im
	}
	if str(o.IBG) != "" && str(o.Street) != "" {
		number := strings.TrimSpace(str(o.Number))
		if number == "" {
			number = "S/N"
		}
		end := map[string]any{"endNac": map[string]any{"cMun": str(o.IBG), "CEP": digits.ReplaceAllString(str(o.ZipCode), "")},
			"xLgr": limit(str(o.Street), 255), "nro": limit(number, 60)}
		if c := strings.TrimSpace(str(o.Compl)); c != "" {
			end["xCpl"] = limit(c, 156)
		}
		if d := strings.TrimSpace(str(o.District)); d != "" {
			end["xBairro"] = limit(d, 60)
		}
		toma["end"] = end
	}
	return toma, nil
}

// nfseMissing are the codes of missing (GET /fiscal/settings) that stop an NFS-e
var nfseMissing = map[string]string{
	"email": "o e-mail da empresa", "address": "o endereço completo da empresa",
	"municipalRegistration": "a inscrição municipal", "nationalCode": "o código de tributação nacional do serviço",
	"city": "uma cidade atendida pela emissão", "prefectureCredentials": "as credenciais da prefeitura",
	"certificate": "o certificado digital", "certificateExpired": "um certificado digital dentro da validade",
}

func notReady(detail string) error {
	return core.NewProblem(http.StatusUnprocessableEntity, "fiscal_not_ready", "Emissão fiscal incompleta", detail)
}

// issueNFSe is POST /v1/service-orders/{id}/nfse: the NFS-e of the services of a completed
// (or delivered) order. 202 with the document: pending, or final if the ACBr API answered so.
func (h *handlers) issueNFSe(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	// The order of another company is not found, before anything else is said
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var found bool
		err := q.QueryRow(ctx, "select true from service_order where tenant_id = $1 and id = $2", tenant, id).Scan(&found)
		if core.IsNoRows(err) {
			return core.NotFound()
		}
		return core.DBErr(err)
	}); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	co, err := h.company(ctx, tenant)
	if err != nil {
		return err
	}
	var s *settings
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		s, err = load(ctx, q, tenant, false)
		return err
	}); err != nil {
		return err
	}
	if !s.NFSeEnabled {
		return notReady("A emissão de NFS-e não está ligada em Configurações › Fiscal.")
	}
	var lacks []string
	for _, m := range missing(co, s, time.Now()) {
		if text, ok := nfseMissing[m]; ok {
			lacks = append(lacks, text)
		}
	}
	if len(lacks) > 0 {
		return notReady("Para emitir a NFS-e, falta " + strings.Join(lacks, ", ") + ". Complete em Configurações › Fiscal.")
	}
	if err := h.synced(ctx, tenant, caller.UserID); err != nil {
		return err
	}
	docID := core.NewID()
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	o, err := loadOrderNFSe(ctx, tx, tenant, id)
	if err != nil {
		return err
	}
	if o.Status != "completed" && o.Status != "delivered" {
		return core.InvalidStatus(o.Status, "emitir a NFS-e de")
	}
	code, err := serviceCode(o, s)
	if err != nil {
		return err
	}
	if err := checkPlan(ctx, tx, tenant); err != nil {
		return err
	}
	body, amount, err := dps(docID, co, s, o, code, tx.Now)
	if err != nil {
		return err
	}
	request, err := json.Marshal(body)
	if err != nil {
		return err
	}
	err = tx.X(`insert into fiscal_document (tenant_id, id, kind, environment, source_type, source_id, source_code, status,
		customer_name, amount, request, next_check_at, created_at, created_by, updated_at, updated_by)
		values ($1, $2, 'nfse', $3, 'service_order', $4, $5, 'pending', $6, $7, $8, $9, $9, $10, $9, $10)`,
		tenant, docID, s.NFSeEnvironment, id, o.Code, o.CustomerName, amount, request, tx.Now, caller.UserID)
	if errors.Is(err, core.ErrConflict) {
		return core.Conflict("fiscal_document_exists", "A OS já tem uma NFS-e emitida ou em processamento.")
	}
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	d, err := h.check(ctx, false, tenant, docID, caller.UserID, time.Now(), true)
	if err != nil {
		return err
	}
	return core.JSONStatus(c, http.StatusAccepted, d.view())
}

// ---- following a document

// nfseStatus is the status of the document for the one of the ACBr API
func nfseStatus(status string) string {
	switch status {
	case "autorizada":
		return Authorized
	case "negada":
		return Rejected
	case "cancelada", "substituida":
		return Cancelled
	case "erro":
		return Failed
	}
	return Pending
}

// refused is an answer of the ACBr API that sending again would not change: a 4xx but 401
// and 429 (no credits included)
func refused(err error) (*acbrError, bool) {
	var e *acbrError
	if errors.As(err, &e) && e.status >= 400 && e.status < 500 && e.status != http.StatusUnauthorized &&
		e.status != http.StatusTooManyRequests {
		return e, true
	}
	return nil, false
}

func (d *document) applyNFSe(n *NFSe, now time.Time) {
	if n.ID != "" {
		d.ACBrID = &n.ID
	}
	before := d.Status
	d.Status = nfseStatus(n.Status)
	if n.Number != "" {
		d.Number = &n.Number
	}
	if n.DPS != nil && n.DPS.Series != "" {
		d.Series = &n.DPS.Series
	}
	if n.VerificationCode != "" {
		d.VerificationCode = &n.VerificationCode
	}
	if n.LinkURL != "" {
		d.LinkURL = &n.LinkURL
	}
	if t, err := time.Parse(time.RFC3339, n.IssuedAt); err == nil {
		d.IssuedAt = &t
	}
	if n.Messages != nil {
		d.Messages = n.Messages
	}
	if d.Status == Authorized && before != Authorized {
		d.AuthorizedAt = &now
	}
	if d.Status == Cancelled && d.CancelledAt == nil {
		d.CancelledAt = &now
	}
}

// following is when to ask the ACBr API again: every 30 s in the first hour, then every 10 min
func following(d *document, now time.Time) *time.Time {
	if d.Status != Pending && d.Status != Cancelling {
		return nil
	}
	next := now.Add(30 * time.Second)
	since := d.CreatedAt
	if d.CancelRequested != nil {
		since = *d.CancelRequested
	}
	if now.Sub(since) > time.Hour {
		next = now.Add(10 * time.Minute)
	}
	return &next
}

// check asks the ACBr API about a pending or cancelling document and keeps the answer: the
// first sending (or a sending again, when it never reached it), the nota, its cancellation.
// After 24 h without an answer the document is an error (a cancellation goes back to
type docLock struct {
	mu   sync.Mutex
	refs int
}

var docLocks = struct {
	mu sync.Mutex
	m  map[uuid.UUID]*docLock
}{m: map[uuid.UUID]*docLock{}}

// lockDocument serializes in-process ACBr checks per document without holding a DB transaction.
func lockDocument(id uuid.UUID) func() {
	docLocks.mu.Lock()
	l := docLocks.m[id]
	if l == nil {
		l = &docLock{}
		docLocks.m[id] = l
	}
	l.refs++
	docLocks.mu.Unlock()
	l.mu.Lock()
	return func() {
		l.mu.Unlock()
		docLocks.mu.Lock()
		l.refs--
		if l.refs == 0 {
			delete(docLocks.m, id)
		}
		docLocks.mu.Unlock()
	}
}

// authorized). first is the request that created it: an error is answered, not only kept.
func (h *handlers) check(ctx context.Context, platform bool, tenant string, id uuid.UUID, actor uuid.UUID, now time.Time, first bool) (*document, error) {
	unlock := lockDocument(id)
	defer unlock()
	var d *document
	if err := h.app.DB.Global(ctx, func(q core.Querier) error {
		var err error
		if platform {
			d, err = loadPlatformDocument(ctx, q, "", id, false)
		} else {
			d, err = loadDocument(ctx, q, tenant, id, false)
		}
		return err
	}); err != nil {
		return nil, err
	}
	if d.Status != Pending && d.Status != Cancelling {
		return d, nil
	}
	before := d.Status
	var err error
	switch {
	case d.Kind == "nfe" || d.Kind == "nfce":
		err = h.checkNFe(ctx, d, now)
	case d.Status == Pending && d.ACBrID == nil:
		var n *NFSe
		n, err = h.acbr.IssueNFSe(ctx, d.Request)
		if err == nil {
			d.applyNFSe(n, now)
		}
	case d.Status == Pending:
		var n *NFSe
		n, err = h.acbr.NFSe(ctx, *d.ACBrID)
		if err == nil {
			d.applyNFSe(n, now)
		}
	default:
		var cancel *Cancellation
		cancel, err = h.acbr.NFSeCancellation(ctx, *d.ACBrID)
		if err == nil {
			d.applyCancellation(cancel, now)
		}
	}
	if e, ok := refused(err); ok {
		// What the ACBr API refuses stays refused: the document is an error with its message
		d.Messages = []Message{{Code: e.code, Description: e.message}}
		if d.Status == Cancelling {
			d.Status, d.CancelRequested, d.CancelReason = Authorized, nil, nil
		} else {
			d.Status = Failed
		}
		if e.status == http.StatusPaymentRequired {
			slog.Error("ACBr API: no credits", "code", e.code, "message", e.message)
		}
		err = nil
	}
	if err != nil {
		// Not reached, or not answered: asked again later
		slog.Warn("A fiscal document was not checked", "document", d.ID, "error", err)
	}
	if d.Status == Pending || d.Status == Cancelling {
		since := d.CreatedAt
		if d.CancelRequested != nil {
			since = *d.CancelRequested
		}
		if now.Sub(since) > 24*time.Hour {
			d.Messages = []Message{{Code: "timeout", Description: "Sem resposta da SEFAZ ou da prefeitura em 24 horas."}}
			if d.Status == Cancelling {
				d.Status, d.CancelRequested, d.CancelReason = Authorized, nil, nil
			} else {
				d.Status = Failed
			}
		}
	}
	if d.Status == Authorized && before != Authorized && d.XMLPath == nil {
		h.keep(ctx, d, "xml")
	}
	tx, err := h.begin(ctx, d, actor)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	// Re-load FOR UPDATE to ensure a concurrent transition (e.g. cancel) is not overwritten.
	var current *document
	if d.Platform {
		current, err = loadPlatformDocument(ctx, tx, "", d.ID, true)
	} else {
		current, err = loadDocument(ctx, tx, d.Tenant, d.ID, true)
	}
	if err != nil {
		return nil, err
	}
	if current.Status != before {
		return current, nil
	}
	tx.Now = now
	if err := store(tx, d, following(d, now)); err != nil {
		return nil, err
	}
	return d, tx.Commit()
}

// begin is a transaction of the company of the document, or of the global tables for one of
// the platform
func (h *handlers) begin(ctx context.Context, d *document, actor uuid.UUID) (*core.Tx, error) {
	if d.Platform {
		return core.Begin(ctx, h.app, "", actor)
	}
	return core.Begin(ctx, h.app, d.Tenant, actor)
}

func (d *document) applyCancellation(c *Cancellation, now time.Time) {
	if c.Messages != nil {
		d.Messages = c.Messages
	}
	switch c.Status {
	case "concluido":
		d.Status, d.CancelledAt = Cancelled, &now
	case "rejeitado", "erro":
		d.Status, d.CancelRequested, d.CancelReason = Authorized, nil, nil
	}
}

// keep downloads the PDF or the XML of an authorized nota into the storage; a failure leaves
// it for the next download
func (h *handlers) keep(ctx context.Context, d *document, kind string) {
	if d.ACBrID == nil {
		return
	}
	data, err := h.acbr.File(ctx, d.Kind, *d.ACBrID, kind)
	if err != nil {
		slog.Warn("The file of a fiscal document was not downloaded", "document", d.ID, "kind", kind, "error", err)
		return
	}
	key := fmt.Sprintf("%s/fiscal/%s/%s.%s", d.Tenant, d.Kind, d.ID, kind)
	if d.Platform {
		key = fmt.Sprintf("platform/fiscal/%s/%s.%s", d.Kind, d.ID, kind)
	}
	mime := "application/pdf"
	if kind == "xml" {
		mime = "application/xml"
	}
	if err := h.app.Images.Storage.Put(ctx, key, data, mime, "private, max-age=86400"); err != nil {
		slog.Warn("The file of a fiscal document was not stored", "document", d.ID, "kind", kind, "error", err)
		return
	}
	if kind == "xml" {
		d.XMLPath = &key
		if d.Kind == "nfce" {
			d.QRCode, d.ConsultURL = supplement(data)
		}
	} else {
		d.PDFPath = &key
	}
}

// supplement is the QR code and the address of the consultation of an NFC-e (infNFeSupl), read
// from its XML (the procNFe of the ACBr API)
func supplement(data []byte) (*string, *string) {
	var x struct {
		QRCode string `xml:"NFe>infNFeSupl>qrCode"`
		URL    string `xml:"NFe>infNFeSupl>urlChave"`
	}
	if err := xml.Unmarshal(data, &x); err != nil || strings.TrimSpace(x.QRCode) == "" {
		// The nota alone (without the procNFe)
		var n struct {
			QRCode string `xml:"infNFeSupl>qrCode"`
			URL    string `xml:"infNFeSupl>urlChave"`
		}
		if xml.Unmarshal(data, &n) != nil {
			return nil, nil
		}
		x.QRCode, x.URL = n.QRCode, n.URL
	}
	return nonEmpty(limit(strings.TrimSpace(x.QRCode), 1000)), nonEmpty(limit(strings.TrimSpace(x.URL), 255))
}

// Poll is the job of the documents (every 30 s, one replica at a time): the pending and the
// cancelling whose time came, and the pending events (11 §11.4), oldest first
func Poll(ctx context.Context, app *core.App, now time.Time) (int, error) {
	acbr := clientOf(app)
	if acbr == nil {
		return 0, nil
	}
	conn, err := app.DB.Acquire(ctx)
	if err != nil {
		return 0, err
	}
	defer conn.Release()
	var locked bool
	if err := conn.QueryRow(ctx, "select pg_try_advisory_lock($1)", DocumentsLock).Scan(&locked); err != nil || !locked {
		return 0, err
	}
	defer conn.Exec(context.WithoutCancel(ctx), "select pg_advisory_unlock($1)", DocumentsLock)
	rows, err := conn.Query(ctx, `select * from (select 'document', tenant_id, id, next_check_at from fiscal_document
		where status in ('pending', 'cancelling') and next_check_at <= $1
		union all select 'platform', company_id, id, next_check_at from platform_fiscal_document
		where status in ('pending', 'cancelling') and next_check_at <= $1
		union all select 'event', tenant_id, id, next_check_at from fiscal_event
		where status = 'pending' and next_check_at <= $1) d order by next_check_at limit 50`, now)
	if err != nil {
		return 0, core.DBErr(err)
	}
	type due struct {
		kind   string
		tenant string
		id     uuid.UUID
		at     time.Time
	}
	list, err := pgx.CollectRows(rows, func(row pgx.CollectableRow) (due, error) {
		var d due
		return d, row.Scan(&d.kind, &d.tenant, &d.id, &d.at)
	})
	if err != nil {
		return 0, core.DBErr(err)
	}
	h := &handlers{app: app, acbr: acbr}
	checked := 0
	for _, d := range list {
		if d.kind == "event" {
			if _, err := h.checkEvent(ctx, d.tenant, d.id, uuid.Nil, now); err != nil {
				slog.Warn("Fiscal poll event failed", "event", d.id, "error", err)
				continue
			}
			checked++
			continue
		}
		if _, err := h.check(ctx, d.kind == "platform", d.tenant, d.id, uuid.Nil, now, false); err != nil {
			slog.Warn("Fiscal poll document failed", "document", d.id, "error", err)
			continue
		}
		checked++
	}
	return checked, nil
}

// ---- the routes of a document

func (h *handlers) getDocument(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, id, err := h.app.StartWithID(c, "fiscal.read", "id")
	if err != nil {
		return err
	}
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		d, err = loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	view, err := h.fullView(ctx, d)
	if err != nil {
		return err
	}
	return core.OK(c, view)
}

// refreshDocument is POST /v1/fiscal-documents/{id}/refresh: the ACBr API asked now
func (h *handlers) refreshDocument(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		_, err := loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	if h.acbr == nil {
		return Unavailable()
	}
	d, err := h.check(ctx, false, tenant, id, caller.UserID, time.Now(), false)
	if err != nil {
		return err
	}
	return core.OK(c, d.view())
}

type cancelRequest struct {
	Reason string  `json:"reason"`
	Code   *string `json:"code"`
}

// cancelDocument is POST /v1/fiscal-documents/{id}/cancel: an authorized nota, with the reason
// (15 to 255 characters) and the code where the prefecture asks one
func (h *handlers) cancelDocument(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r cancelRequest
	if err := body.Parse("request", &r); err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.manage")
	if err != nil {
		return err
	}
	// The document of another company is not found, whatever the body
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		d, err = loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	var e core.Errors
	r.Reason = strings.TrimSpace(r.Reason)
	if n := core.Length(r.Reason); n < 15 || n > 255 {
		e.Add("reason", "O motivo tem de 15 a 255 caracteres.")
	}
	code := strings.TrimSpace(str(r.Code))
	if core.Length(code) > 10 {
		e.Add("code", "Até 10 caracteres.")
	}
	if err := e.Check(); err != nil {
		return err
	}
	d, err = h.cancel(ctx, d, r.Reason, code, caller.UserID)
	if err != nil {
		return err
	}
	return core.OK(c, d.view())
}

// cancel asks the cancellation of an authorized nota; its refusal is 422 fiscal_rejected
func (h *handlers) cancel(ctx context.Context, d *document, reason, code string, actor uuid.UUID) (*document, error) {
	if d.Status != Authorized || d.ACBrID == nil {
		return nil, core.InvalidStatus(d.Status, "cancelar")
	}
	now := time.Now()
	// The SEFAZ takes the cancellation of an NF-e up to 24 h after its authorization
	if d.Kind == "nfe" && d.AuthorizedAt != nil && now.Sub(*d.AuthorizedAt) > 24*time.Hour {
		return nil, core.NewProblem(http.StatusUnprocessableEntity, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
			"A NF-e só pode ser cancelada até 24 horas depois da autorização. Depois disso, emita uma NF-e de devolução ou procure a SEFAZ do estado.")
	}
	// The NFC-e: up to 24 h in the layout; many states take it only in the first 30 minutes,
	// and their refusal comes as fiscal_rejected
	if d.Kind == "nfce" && d.AuthorizedAt != nil && now.Sub(*d.AuthorizedAt) > 24*time.Hour {
		return nil, core.NewProblem(http.StatusUnprocessableEntity, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
			"A NFC-e só pode ser cancelada até 24 horas depois da autorização (em muitos estados, só nos primeiros 30 minutos). Depois disso, procure a SEFAZ do estado.")
	}
	if h.acbr == nil {
		return nil, Unavailable()
	}
	d.CancelReason, d.CancelRequested, d.Status = &reason, &now, Cancelling
	var said []Message
	if d.Kind == "nfe" || d.Kind == "nfce" {
		event, err := h.acbr.CancelNFe(ctx, d.Kind, *d.ACBrID, reason)
		if err != nil {
			return nil, Problem(err)
		}
		d.applyNFeCancellation(event, now)
		said = event.Messages()
	} else {
		cancel, err := h.acbr.CancelNFSe(ctx, *d.ACBrID, code, reason)
		if err != nil {
			return nil, Problem(err)
		}
		d.applyCancellation(cancel, now)
		said = cancel.Messages
	}
	if d.Status == Authorized {
		// Refused by the SEFAZ or the prefecture: its messages, and the nota stays authorized
		messages := []string{}
		for _, m := range said {
			messages = append(messages, strings.TrimSpace(m.Code+" "+m.Description))
		}
		detail := "A prefeitura recusou o cancelamento."
		if d.Kind != "nfse" {
			detail = "A SEFAZ recusou o cancelamento."
		}
		if len(messages) > 0 {
			detail += " " + strings.Join(messages, "; ")
		}
		return nil, core.NewProblem(http.StatusUnprocessableEntity, "fiscal_rejected", "Cancelamento recusado", detail)
	}
	tx, err := h.begin(ctx, d, actor)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	if err := store(tx, d, following(d, now)); err != nil {
		return nil, err
	}
	return d, tx.Commit()
}

type emailRequest struct {
	Emails []string `json:"emails"`
}

// emailDocument is POST /v1/fiscal-documents/{id}/email: the nota sent by the ACBr API to
// the addresses given, or to the e-mail of the customer
func (h *handlers) emailDocument(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var r emailRequest
	if err := body.ParseOptional(&r); err != nil {
		return err
	}
	tenant, err := caller.Allow("fiscal.issue")
	if err != nil {
		return err
	}
	var e core.Errors
	if len(r.Emails) > 5 {
		e.Add("emails", "Até 5 endereços.")
	}
	for i, address := range r.Emails {
		if !core.IsEmail(address) {
			e.Add(fmt.Sprintf("emails[%d]", i), "E-mail inválido.")
		}
	}
	if err := e.Check(); err != nil {
		return err
	}
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		d, err = loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	if d.Status != Authorized || d.ACBrID == nil {
		return core.InvalidStatus(d.Status, "enviar por e-mail")
	}
	if h.acbr == nil {
		return Unavailable()
	}
	if err := h.acbr.Email(ctx, d.Kind, *d.ACBrID, r.Emails); err != nil {
		return Problem(err)
	}
	return core.NoContent(c)
}

// documentFile is GET /v1/fiscal-documents/{id}/pdf and /xml: a link to the file in the
// storage, downloaded from the ACBr API the first time
func (h *handlers) documentFile(c fiber.Ctx, kind string) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.read", "id")
	if err != nil {
		return err
	}
	var d *document
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		d, err = loadDocument(ctx, q, tenant, id, false)
		return err
	}); err != nil {
		return err
	}
	return h.file(c, d, kind, caller.UserID)
}

// file is the link of the PDF or the XML of an authorized nota, downloaded into the storage
// the first time
func (h *handlers) file(c fiber.Ctx, d *document, kind string, actor uuid.UUID) error {
	ctx := c.Context()
	if (d.Status != Authorized && d.Status != Cancelling && d.Status != Cancelled) || d.ACBrID == nil {
		return core.InvalidStatus(d.Status, "baixar")
	}
	path := d.PDFPath
	if kind == "xml" {
		path = d.XMLPath
	}
	if path == nil {
		if h.acbr == nil {
			return Unavailable()
		}
		h.keep(ctx, d, kind)
		path = d.PDFPath
		if kind == "xml" {
			path = d.XMLPath
		}
		if path == nil {
			return core.NewProblem(http.StatusBadGateway, "fiscal_provider_error", "Falha na ACBr API",
				"O arquivo da nota não pôde ser baixado agora. Tente de novo em instantes.")
		}
		tx, err := h.begin(ctx, d, actor)
		if err != nil {
			return err
		}
		defer tx.Close()
		column := "pdf_path"
		if kind == "xml" {
			column = "xml_path"
		}
		table, owner := d.table()
		if err := tx.X("update "+table+" set "+column+" = $3 where "+owner+" = $1 and id = $2", d.Tenant, d.ID, *path); err != nil {
			return err
		}
		if err := tx.Commit(); err != nil {
			return err
		}
	}
	name := d.Kind + "-" + d.SourceCode
	if d.Number != nil {
		name = d.Kind + "-" + *d.Number
	}
	return core.OK(c, core.Obj("url", h.app.Images.Presigned(ctx, *path), "fileName", name+"."+kind))
}

// listDocuments is GET /v1/fiscal-documents: newest first, by kind, status, source and period
func (h *handlers) listDocuments(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "fiscal.read")
	if err != nil {
		return err
	}
	origin := core.OriginOf(c)
	page, size, err := core.Paging(origin)
	if err != nil {
		return err
	}
	where := []string{"tenant_id = $1"}
	args := []any{tenant}
	add := func(clause string, value any) {
		args = append(args, value)
		where = append(where, strings.ReplaceAll(clause, "?", fmt.Sprintf("$%d", len(args))))
	}
	var e core.Errors
	for name, values := range map[string][]string{
		"kind": {"nfe", "nfce", "nfse"}, "status": {Pending, Authorized, Rejected, Failed, Cancelling, Cancelled, Denied},
		"sourceType": {"service_order", "sales_order"},
	} {
		if v, ok := origin.Param(name); ok && v != "" {
			found := false
			for _, x := range values {
				found = found || x == v
			}
			if !found {
				e.Add(name, "Valor inválido.")
				continue
			}
			add(map[string]string{"kind": "kind = ?", "status": "status = ?", "sourceType": "source_type = ?"}[name], v)
		}
	}
	source, err := origin.UUIDParam("sourceId")
	if err != nil {
		return err
	}
	if source != nil {
		add("source_id = ?", *source)
	}
	from, err := origin.DateParam("from")
	if err != nil {
		return err
	}
	if from != nil {
		add("created_at >= ?", time.Date(from.Year(), from.Month(), from.Day(), 0, 0, 0, 0, brt))
	}
	to, err := origin.DateParam("to")
	if err != nil {
		return err
	}
	if to != nil {
		add("created_at < ?", time.Date(to.Year(), to.Month(), to.Day()+1, 0, 0, 0, 0, brt))
	}
	if err := e.Check(); err != nil {
		return err
	}
	filter := strings.Join(where, " and ")
	items := []any{}
	var total int64
	n := len(args)
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := q.QueryRow(ctx, "select count(*) from fiscal_document where "+filter, args...).Scan(&total); err != nil {
			return core.DBErr(err)
		}
		rows, err := q.Query(ctx, "select "+documentColumns+" from fiscal_document where "+filter+
			fmt.Sprintf(" order by created_at desc, id desc limit $%d offset $%d", n+1, n+2), append(args, size, page*size)...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			d, err := scanDocument(rows)
			if err != nil {
				return core.DBErr(err)
			}
			items = append(items, d.view())
		}
		return core.DBErr(rows.Err())
	}); err != nil {
		return err
	}
	return core.Page(c, origin, items, page, size, total)
}
