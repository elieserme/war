package purchases

// The import of the NF-e of the supplier (04 §7): the XML read by the API, given by the user or
// fetched by its key from the distribution of the DF-e (fiscal.PurchaseXML). The preview says,
// for each item of the note, the product of the company it matches (by the barcode, or by the
// description the same supplier used in a past receipt, or by the supplier's code in a past
// order); the import makes the draft receipt with the products the user linked, the products
// they asked to create from the note and, when it is new, the supplier, all in one transaction.

import (
	"bytes"
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"regexp"
	"strings"
	"time"
	"unicode/utf8"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/fiscal"
	"decisao/internal/registers"
	"decisao/internal/stock"
)

// ---- the XML

type nfeAddress struct {
	Street     string `xml:"xLgr"`
	Number     string `xml:"nro"`
	Complement string `xml:"xCpl"`
	District   string `xml:"xBairro"`
	CityCode   string `xml:"cMun"`
	City       string `xml:"xMun"`
	State      string `xml:"UF"`
	ZipCode    string `xml:"CEP"`
	Phone      string `xml:"fone"`
}

type nfeParty struct {
	CNPJ      string     `xml:"CNPJ"`
	CPF       string     `xml:"CPF"`
	Name      string     `xml:"xNome"`
	TradeName string     `xml:"xFant"`
	IE        string     `xml:"IE"`
	Address   nfeAddress `xml:"enderEmit"`
}

func (p nfeParty) document() string {
	if p.CNPJ != "" {
		return strings.ToUpper(strings.TrimSpace(p.CNPJ))
	}
	return strings.TrimSpace(p.CPF)
}

type nfeDet struct {
	Number string `xml:"nItem,attr"`
	Prod   struct {
		Code        string `xml:"cProd"`
		EAN         string `xml:"cEAN"`
		Description string `xml:"xProd"`
		NCM         string `xml:"NCM"`
		CEST        string `xml:"CEST"`
		CFOP        string `xml:"CFOP"`
		Unit        string `xml:"uCom"`
		Quantity    string `xml:"qCom"`
		UnitValue   string `xml:"vUnCom"`
		Value       string `xml:"vProd"`
		EANTrib     string `xml:"cEANTrib"`
		Discount    string `xml:"vDesc"`
		// The lots of the item (grupo rastro): number, quantity, manufacturing and expiration
		Lots []struct {
			Number        string `xml:"nLote"`
			Quantity      string `xml:"qLote"`
			Manufacturing string `xml:"dFab"`
			Expiration    string `xml:"dVal"`
		} `xml:"rastro"`
	} `xml:"prod"`
}

type infNFe struct {
	ID  string `xml:"Id,attr"`
	Ide struct {
		Number    string `xml:"nNF"`
		Series    string `xml:"serie"`
		Model     string `xml:"mod"`
		Kind      string `xml:"tpNF"`
		IssuedAt  string `xml:"dhEmi"`
		IssueDate string `xml:"dEmi"`
	} `xml:"ide"`
	Emit  nfeParty `xml:"emit"`
	Dest  nfeParty `xml:"dest"`
	Det   []nfeDet `xml:"det"`
	Total struct {
		ICMS struct {
			Products string `xml:"vProd"`
			Freight  string `xml:"vFrete"`
			Discount string `xml:"vDesc"`
			Total    string `xml:"vNF"`
		} `xml:"ICMSTot"`
	} `xml:"total"`
}

type infProt struct {
	Key    string `xml:"chNFe"`
	Status string `xml:"cStat"`
}

// note is an NF-e read from its XML
type note struct {
	inf  infNFe
	prot *infProt
	key  string
}

var keyDigits = regexp.MustCompile(`^[0-9]{44}$`)

// ValidKey tells a key of 44 digits with its check digit (mod 11)
func ValidKey(key string) bool {
	if !keyDigits.MatchString(key) {
		return false
	}
	sum, weight := 0, 2
	for i := 42; i >= 0; i-- {
		sum += int(key[i]-'0') * weight
		if weight++; weight > 9 {
			weight = 2
		}
	}
	digit := 11 - sum%11
	if digit >= 10 {
		digit = 0
	}
	return int(key[43]-'0') == digit
}

func invalidXML(detail string) error {
	return core.Invalid("xml", detail)
}

// readNote reads the NF-e (an nfeProc, or the NFe alone) of the XML
func readNote(data []byte) (*note, error) {
	decoder := xml.NewDecoder(bytes.NewReader(data))
	decoder.Strict = true
	// The NF-e is UTF-8; an ISO-8859-1 declaration is read as it is
	decoder.CharsetReader = func(_ string, input io.Reader) (io.Reader, error) { return input, nil }
	n := &note{}
	found := false
	for {
		token, err := decoder.Token()
		if errors.Is(err, io.EOF) {
			break
		}
		if err != nil {
			return nil, invalidXML("O arquivo não é um XML válido.")
		}
		start, ok := token.(xml.StartElement)
		if !ok {
			continue
		}
		switch start.Name.Local {
		case "infNFe":
			if found {
				return nil, invalidXML("O XML tem mais de uma NF-e.")
			}
			if err := decoder.DecodeElement(&n.inf, &start); err != nil {
				return nil, invalidXML("O XML da NF-e não pôde ser lido.")
			}
			found = true
		case "infProt":
			var prot infProt
			if err := decoder.DecodeElement(&prot, &start); err != nil {
				return nil, invalidXML("O protocolo da NF-e não pôde ser lido.")
			}
			n.prot = &prot
		}
	}
	if !found {
		return nil, invalidXML("O XML não é de uma NF-e.")
	}
	n.key = strings.TrimPrefix(strings.TrimSpace(n.inf.ID), "NFe")
	if !ValidKey(n.key) {
		return nil, invalidXML("A chave de acesso da NF-e é inválida.")
	}
	if n.prot != nil && n.prot.Status != "" && n.prot.Status != "100" && n.prot.Status != "150" {
		return nil, invalidXML(fmt.Sprintf("A NF-e não está autorizada (situação %s na SEFAZ).", n.prot.Status))
	}
	if len(n.inf.Det) == 0 {
		return nil, invalidXML("A NF-e não tem itens.")
	}
	if len(n.inf.Det) > 500 {
		return nil, invalidXML("A NF-e tem mais de 500 itens.")
	}
	if n.inf.Emit.document() == "" {
		return nil, invalidXML("A NF-e não tem o documento do emitente.")
	}
	return n, nil
}

func amount(text string) decimal.Decimal {
	d, err := decimal.NewFromString(strings.TrimSpace(text))
	if err != nil {
		return decimal.Zero
	}
	return d
}

func limit(text string, n int) string {
	text = strings.TrimSpace(text)
	if utf8.RuneCountInString(text) <= n {
		return text
	}
	return string([]rune(text)[:n])
}

func optional(text string) *string {
	if text = strings.TrimSpace(text); text == "" {
		return nil
	}
	return &text
}

var (
	ncmPattern  = regexp.MustCompile(`^[0-9]{8}$`)
	cestPattern = regexp.MustCompile(`^[0-9]{7}$`)
)

func matching(pattern *regexp.Regexp, text string) *string {
	if text = strings.TrimSpace(text); pattern.MatchString(text) {
		return &text
	}
	return nil
}

// gtin is the barcode of the item: the GTIN of the commercial unit, or of the taxed one
func (d nfeDet) gtin() *string {
	for _, code := range []string{d.Prod.EAN, d.Prod.EANTrib} {
		code = strings.TrimSpace(code)
		if code != "" && core.IsValidGTIN(code) {
			return &code
		}
	}
	return nil
}

// issueDate is the date of issue (YYYY-MM-DD) of the note
func (n *note) issueDate() *string {
	for _, text := range []string{n.inf.Ide.IssuedAt, n.inf.Ide.IssueDate} {
		if len(text) >= 10 {
			if _, err := time.Parse("2006-01-02", text[:10]); err == nil {
				date := text[:10]
				return &date
			}
		}
	}
	return nil
}

// costs are the freight and the other costs of the note: what its total has beyond the
// products less the discounts (IPI, ST, insurance, other expenses)
func (n *note) costs() (freight, other decimal.Decimal) {
	t := n.inf.Total.ICMS
	freight = amount(t.Freight)
	other = amount(t.Total).Sub(amount(t.Products)).Add(amount(t.Discount)).Sub(freight)
	if other.IsNegative() {
		other = decimal.Zero
	}
	return freight.Round(2), other.Round(2)
}

// ---- the preview

type matchedProduct struct {
	ID        uuid.UUID `json:"id"`
	Name      string    `json:"name"`
	SKU       string    `json:"sku"`
	Barcode   *string   `json:"barcode"`
	SalePrice string    `json:"salePrice"`
	Unit      string    `json:"unit"`
}

type previewItem struct {
	Number         int             `json:"number"`
	Code           string          `json:"code"`
	Barcode        *string         `json:"barcode"`
	Description    string          `json:"description"`
	NCM            *string         `json:"ncm"`
	CEST           *string         `json:"cest"`
	CFOP           string          `json:"cfop"`
	Unit           string          `json:"unit"`
	UnitID         *uuid.UUID      `json:"unitId"`
	Quantity       string          `json:"quantity"`
	UnitCost       string          `json:"unitCost"`
	DiscountAmount string          `json:"discountAmount"`
	Total          string          `json:"total"`
	Product        *matchedProduct `json:"product"`
	Match          *string         `json:"match"`
}

type previewSupplier struct {
	Document          string     `json:"document"`
	PersonType        string     `json:"personType"`
	Name              string     `json:"name"`
	TradeName         *string    `json:"tradeName"`
	StateRegistration *string    `json:"stateRegistration"`
	City              *string    `json:"city"`
	State             *string    `json:"state"`
	PartnerID         *uuid.UUID `json:"partnerId"`
	PartnerName       *string    `json:"partnerName"`
	IsSupplier        bool       `json:"isSupplier"`
}

type receiptRef struct {
	ID     uuid.UUID `json:"id"`
	Code   string    `json:"code"`
	Status string    `json:"status"`
}

type preview struct {
	XML               string          `json:"xml"`
	Key               string          `json:"key"`
	Number            string          `json:"number"`
	Series            string          `json:"series"`
	IssueDate         *string         `json:"issueDate"`
	Supplier          previewSupplier `json:"supplier"`
	RecipientDocument string          `json:"recipientDocument"`
	ForThisCompany    bool            `json:"forThisCompany"`
	ProductsTotal     string          `json:"productsTotal"`
	DiscountAmount    string          `json:"discountAmount"`
	FreightAmount     string          `json:"freightAmount"`
	OtherCosts        string          `json:"otherCosts"`
	Total             string          `json:"total"`
	Items             []previewItem   `json:"items"`
	Receipt           *receiptRef     `json:"receipt"`
}

func personType(document string) string {
	if len(document) == 11 {
		return "individual"
	}
	return "company"
}

// unitCost is the cost of a unit for the quantity: the value of the item / quantity
func unitCost(value, quantity decimal.Decimal) decimal.Decimal {
	if !quantity.IsPositive() {
		return decimal.Zero
	}
	return value.DivRound(quantity, 4)
}

func key(text string) string { return strings.ToLower(strings.TrimSpace(text)) }

// sameRoot tells documents of the same company: the same CNPJ root (head office and branches)
func sameRoot(a, b string) bool {
	if len(a) == 14 && len(b) == 14 {
		return a[:8] == b[:8]
	}
	return a == b
}

// buildPreview is the note with the products, the supplier and the receipt of the company it
// matches
func buildPreview(ctx context.Context, q core.Querier, tenant string, data []byte, n *note) (*preview, error) {
	inf := &n.inf
	freight, other := n.costs()
	document := inf.Emit.document()
	recipient := inf.Dest.document()
	p := &preview{XML: string(data), Key: n.key, Number: strings.TrimSpace(inf.Ide.Number),
		Series: strings.TrimSpace(inf.Ide.Series), IssueDate: n.issueDate(), RecipientDocument: recipient,
		ForThisCompany: recipient == "" || sameRoot(recipient, tenant),
		ProductsTotal:  amount(inf.Total.ICMS.Products).StringFixed(2), DiscountAmount: amount(inf.Total.ICMS.Discount).StringFixed(2),
		FreightAmount: freight.StringFixed(2), OtherCosts: other.StringFixed(2), Total: amount(inf.Total.ICMS.Total).StringFixed(2),
		Supplier: previewSupplier{Document: document, PersonType: personType(document), Name: limit(inf.Emit.Name, 255),
			TradeName: optional(limit(inf.Emit.TradeName, 255)), StateRegistration: optional(limit(inf.Emit.IE, 30)),
			City: optional(inf.Emit.Address.City), State: optional(inf.Emit.Address.State)}}
	// The supplier
	var partner uuid.UUID
	var name string
	var supplier bool
	err := q.QueryRow(ctx, "select id, name, is_supplier from partner where tenant_id = $1 and document = $2",
		tenant, document).Scan(&partner, &name, &supplier)
	switch {
	case err == nil:
		p.Supplier.PartnerID, p.Supplier.PartnerName, p.Supplier.IsSupplier = &partner, &name, supplier
	case !core.IsNoRows(err):
		return nil, core.DBErr(err)
	}
	// A receipt of the note already made
	var ref receiptRef
	err = q.QueryRow(ctx, `select id, code, status from purchase_receipt where tenant_id = $1 and invoice_key = $2
		and status <> 'cancelled' order by created_at desc limit 1`, tenant, n.key).Scan(&ref.ID, &ref.Code, &ref.Status)
	switch {
	case err == nil:
		p.Receipt = &ref
	case !core.IsNoRows(err):
		return nil, core.DBErr(err)
	}
	// The units, by code
	units := map[string]uuid.UUID{}
	rows, err := q.Query(ctx, "select id, code from unit where tenant_id = $1", tenant)
	if err != nil {
		return nil, core.DBErr(err)
	}
	for rows.Next() {
		var id uuid.UUID
		var code string
		if err := rows.Scan(&id, &code); err != nil {
			rows.Close()
			return nil, core.DBErr(err)
		}
		units[strings.ToUpper(code)] = id
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	var barcodes, descriptions, codes []string
	for _, d := range inf.Det {
		if g := d.gtin(); g != nil {
			barcodes = append(barcodes, *g)
		}
		descriptions = append(descriptions, key(d.Prod.Description))
		codes = append(codes, strings.TrimSpace(d.Prod.Code))
	}
	products := map[uuid.UUID]*matchedProduct{}
	read := func(sql string, args ...any) (map[string]uuid.UUID, error) {
		found := map[string]uuid.UUID{}
		rows, err := q.Query(ctx, sql, args...)
		if err != nil {
			return nil, core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var k string
			var m matchedProduct
			var price decimal.Decimal
			if err := rows.Scan(&k, &m.ID, &m.Name, &m.SKU, &m.Barcode, &price, &m.Unit); err != nil {
				return nil, core.DBErr(err)
			}
			m.SalePrice = price.StringFixed(2)
			found[k] = m.ID
			products[m.ID] = &m
		}
		return found, core.DBErr(rows.Err())
	}
	const product = `p.id, p.name, p.sku, p.barcode, p.sale_price, u.code from product p
		join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id`
	byBarcode, err := read("select p.barcode, "+product+" where p.tenant_id = $1 and p.active and p.barcode = any($2)", tenant, barcodes)
	if err != nil {
		return nil, err
	}
	byDescription, byCode := map[string]uuid.UUID{}, map[string]uuid.UUID{}
	if p.Supplier.PartnerID != nil {
		// What the supplier sent before: the description of the item kept by the receipt (the
		// import keeps the one of the note), and the supplier's code of the order items
		if byDescription, err = read(`select distinct on (lower(ri.description)) lower(ri.description), `+product+`
			join purchase_receipt_item ri on ri.tenant_id = p.tenant_id and ri.product_id = p.id
			join purchase_receipt r on r.tenant_id = ri.tenant_id and r.id = ri.receipt_id
			where p.tenant_id = $1 and p.active and r.supplier_id = $2 and r.status <> 'cancelled'
				and lower(ri.description) = any($3)
			order by lower(ri.description), r.created_at desc`, tenant, partner, descriptions); err != nil {
			return nil, err
		}
		if byCode, err = read(`select distinct on (oi.supplier_sku) oi.supplier_sku, `+product+`
			join purchase_order_item oi on oi.tenant_id = p.tenant_id and oi.product_id = p.id
			join purchase_order o on o.tenant_id = oi.tenant_id and o.id = oi.purchase_order_id
			where p.tenant_id = $1 and p.active and o.supplier_id = $2 and oi.supplier_sku = any($3)
			order by oi.supplier_sku, o.created_at desc`, tenant, partner, codes); err != nil {
			return nil, err
		}
	}
	for i, d := range inf.Det {
		quantity, value := amount(d.Prod.Quantity), amount(d.Prod.Value)
		item := previewItem{Number: i + 1, Code: strings.TrimSpace(d.Prod.Code), Barcode: d.gtin(),
			Description: limit(d.Prod.Description, 255), NCM: matching(ncmPattern, d.Prod.NCM),
			CEST: matching(cestPattern, d.Prod.CEST), CFOP: strings.TrimSpace(d.Prod.CFOP),
			Unit: strings.ToUpper(strings.TrimSpace(d.Prod.Unit)), Quantity: quantity.Round(4).StringFixed(4),
			UnitCost: unitCost(value, quantity).StringFixed(4), DiscountAmount: amount(d.Prod.Discount).StringFixed(2),
			Total: value.StringFixed(2)}
		if number, err := fmt.Sscan(strings.TrimSpace(d.Number), &item.Number); err != nil || number != 1 {
			item.Number = i + 1
		}
		if id, ok := units[item.Unit]; ok {
			item.UnitID = &id
		}
		pick := func(id uuid.UUID, ok bool, how string) {
			if ok && item.Product == nil {
				item.Product, item.Match = products[id], &how
			}
		}
		if item.Barcode != nil {
			id, ok := byBarcode[*item.Barcode]
			pick(id, ok, "barcode")
		}
		id, ok := byDescription[key(d.Prod.Description)]
		pick(id, ok, "history")
		id, ok = byCode[item.Code]
		pick(id, ok, "supplier_code")
		p.Items = append(p.Items, item)
	}
	return p, nil
}

// noteBody is {"xml": "..."} of the requests
type noteBody struct {
	XML string `json:"xml"`
}

func readXML(c fiber.Ctx, dst any) error {
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	return body.Parse("body", dst)
}

func (h handlers) answerPreview(c fiber.Ctx, tenant string, data []byte) error {
	n, err := readNote(data)
	if err != nil {
		return err
	}
	var p *preview
	ctx := c.Context()
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		p, err = buildPreview(ctx, q, tenant, data, n)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, p)
}

// parseXML is POST /v1/purchase-receipts/parse-nfe-xml: the preview of the XML given
func (h handlers) parseXML(c fiber.Ctx) error {
	_, tenant, err := h.app.Start(c, "purchase_receipts.create")
	if err != nil {
		return err
	}
	var body noteBody
	if err := readXML(c, &body); err != nil {
		return err
	}
	if strings.TrimSpace(body.XML) == "" {
		return core.Invalid("xml", "Envie o XML da NF-e.")
	}
	return h.answerPreview(c, tenant, []byte(body.XML))
}

// byKey is POST /v1/purchase-receipts/nfe-by-key: the preview of the NF-e of the key, from
// the SEFAZ (fiscal.PurchaseXML)
func (h handlers) byKey(c fiber.Ctx) error {
	caller, tenant, err := h.app.Start(c, "purchase_receipts.create")
	if err != nil {
		return err
	}
	var body struct {
		Key string `json:"key"`
	}
	if err := readXML(c, &body); err != nil {
		return err
	}
	k, _ := core.OnlyDigits(body.Key)
	if !ValidKey(k) {
		return core.Invalid("key", "Chave de acesso inválida: são 44 dígitos.")
	}
	data, err := fiscal.PurchaseXML(c.Context(), h.app, tenant, caller.UserID, k)
	if err != nil {
		return err
	}
	return h.answerPreview(c, tenant, data)
}

// ---- the import

type newProduct struct {
	SKU        *string    `json:"sku"`
	Name       *string    `json:"name"`
	UnitID     *uuid.UUID `json:"unitId"`
	CategoryID *uuid.UUID `json:"categoryId"`
	BrandID    *uuid.UUID `json:"brandId"`
	SalePrice  *string    `json:"salePrice"`
}

type importItem struct {
	Number       int         `json:"number"`
	ProductID    *uuid.UUID  `json:"productId"`
	NewProduct   *newProduct `json:"newProduct"`
	Quantity     *string     `json:"quantity"`
	NewSalePrice *string     `json:"newSalePrice"`
}

type importRequest struct {
	XML                 string       `json:"xml"`
	SupplierID          *uuid.UUID   `json:"supplierId"`
	WarehouseID         *uuid.UUID   `json:"warehouseId"`
	PaymentTermID       *uuid.UUID   `json:"paymentTermId"`
	FinancialCategoryID *uuid.UUID   `json:"financialCategoryId"`
	GeneratePayable     *bool        `json:"generatePayable"`
	Notes               *string      `json:"notes"`
	Items               []importItem `json:"items"`
}

// prefixed is the 422 of a record made by the import, its fields under prefix
func prefixed(err error, prefix string) error {
	var p *core.Problem
	if !errors.As(err, &p) || len(p.Errors) == 0 {
		return err
	}
	fields := map[string][]string{}
	for field, messages := range p.Errors {
		fields[prefix+"."+field] = messages
	}
	return &core.Problem{Status: p.Status, Code: p.Code, Title: p.Title, Detail: p.Detail, Errors: fields}
}

// createRecord makes a record of spec from values as POST /{resource} does (the rules, the
// hooks, the history); the messages name the fields under prefix
func createRecord(tx *core.Tx, caller *core.Caller, spec *core.Spec, values map[string]any, prefix string) (uuid.UUID, error) {
	raw, err := json.Marshal(values)
	if err != nil {
		return uuid.Nil, err
	}
	value, err := core.Decode(raw)
	if err != nil {
		return uuid.Nil, err
	}
	record, err := core.ReadRecord(spec, core.Body{Raw: raw, Value: value, Present: true})
	if err != nil {
		return uuid.Nil, prefixed(err, prefix)
	}
	id := core.NewID()
	record.ID = &id
	if err := spec.Hooks.Validate(tx, caller, record, nil); err != nil {
		return uuid.Nil, prefixed(err, prefix)
	}
	if err := core.Insert(tx, record); err != nil {
		return uuid.Nil, err
	}
	return id, spec.Hooks.AfterCreate(tx, record)
}

func digitsOf(text string) string {
	d, _ := core.OnlyDigits(text)
	return d
}

// supplierValues is the partner of the issuer of the note
func supplierValues(emit nfeParty) map[string]any {
	document := emit.document()
	values := map[string]any{"personType": personType(document), "document": document,
		"name": limit(emit.Name, 255), "isSupplier": true, "isCustomer": false}
	if t := optional(limit(emit.TradeName, 255)); t != nil {
		values["tradeName"] = *t
	}
	if ie := strings.TrimSpace(emit.IE); ie != "" {
		values["stateRegistration"] = limit(ie, 30)
	}
	if phone := digitsOf(emit.Address.Phone); phone != "" {
		values["phone"] = limit(phone, 20)
	}
	a := emit.Address
	if strings.TrimSpace(a.Street) != "" && strings.TrimSpace(a.City) != "" && core.IsValidState(strings.ToUpper(strings.TrimSpace(a.State))) {
		address := map[string]any{"kind": "main", "street": limit(a.Street, 255), "city": limit(a.City, 255),
			"state": strings.ToUpper(strings.TrimSpace(a.State)), "country": "BR", "isDefault": true}
		if zip := digitsOf(a.ZipCode); len(zip) == 8 {
			address["zipCode"] = zip
		}
		if ibge := digitsOf(a.CityCode); len(ibge) == 7 {
			address["cityIbgeCode"] = ibge
		}
		for field, text := range map[string]string{"number": a.Number, "complement": a.Complement, "district": a.District} {
			size := 255
			if field == "number" {
				size = 20
			}
			if t := optional(limit(text, size)); t != nil {
				address[field] = *t
			}
		}
		values["addresses"] = []any{address}
	}
	return values
}

// importSupplier is the supplier of the receipt: the one given, the partner with the document
// of the issuer (made a supplier when it was only a customer) or a new one
func importSupplier(tx *core.Tx, caller *core.Caller, req *importRequest, n *note) (uuid.UUID, error) {
	if req.SupplierID != nil {
		return *req.SupplierID, nil
	}
	document := n.inf.Emit.document()
	existing, err := core.Records(tx.Ctx(), tx, &registers.Partner, func(q *core.Query) {
		q.Push(" and document = ").Bind(document).Push(" for update")
	})
	if err != nil {
		return uuid.Nil, err
	}
	if len(existing) > 0 {
		partner := existing[0]
		if partner.Bool("isSupplier") && partner.Bool("active") {
			return partner.Id(), nil
		}
		if err := caller.Require("partners.update"); err != nil {
			return uuid.Nil, err
		}
		changed := partner.Clone()
		changed.Set("isSupplier", true)
		changed.Set("active", true)
		return partner.Id(), core.Write(tx, partner, changed)
	}
	if err := caller.Require("partners.create"); err != nil {
		return uuid.Nil, err
	}
	return createRecord(tx, caller, &registers.Partner, supplierValues(n.inf.Emit), "supplier")
}

// freeSKU is the SKU for a new product: the one given (422 when taken), or the supplier's
// code of the item (with -2, -3... when taken)
func freeSKU(tx *core.Tx, given *string, code string, used map[string]bool, field string) (string, error) {
	taken := func(sku string) (bool, error) {
		if used[sku] {
			return true, nil
		}
		var found bool
		err := tx.Row("select exists (select 1 from product where tenant_id = $1 and sku = $2)", tx.Tenant, sku).Scan(&found)
		return found, core.DBErr(err)
	}
	if given != nil && strings.TrimSpace(*given) != "" {
		sku := strings.ToUpper(limit(*given, 60))
		busy, err := taken(sku)
		if err != nil {
			return "", err
		}
		if busy {
			return "", core.Invalid(field, "Já existe um produto com este SKU.")
		}
		used[sku] = true
		return sku, nil
	}
	base := strings.ToUpper(limit(code, 55))
	if base == "" {
		base = "NF"
	}
	for n := 1; n < 1000; n++ {
		sku := base
		if n > 1 {
			sku = fmt.Sprintf("%s-%d", base, n)
		}
		busy, err := taken(sku)
		if err != nil {
			return "", err
		}
		if !busy {
			used[sku] = true
			return sku, nil
		}
	}
	return "", core.Invalid(field, "Informe o SKU do produto.")
}

// importProduct makes the product of an item of the note
func importProduct(tx *core.Tx, caller *core.Caller, d nfeDet, given *newProduct, cost decimal.Decimal,
	units map[string]uuid.UUID, used, barcodes map[string]bool, prefix string) (uuid.UUID, error) {
	sku, err := freeSKU(tx, given.SKU, d.Prod.Code, used, prefix+".sku")
	if err != nil {
		return uuid.Nil, err
	}
	name := limit(d.Prod.Description, 255)
	if given.Name != nil && strings.TrimSpace(*given.Name) != "" {
		name = limit(*given.Name, 255)
	}
	values := map[string]any{"sku": sku, "name": name, "costPrice": cost.String(), "kind": "product"}
	switch unit := strings.ToUpper(strings.TrimSpace(d.Prod.Unit)); {
	case given.UnitID != nil:
		values["unitId"] = given.UnitID.String()
	case units[unit] != uuid.Nil:
		values["unitId"] = units[unit].String()
	case units["UN"] != uuid.Nil:
		values["unitId"] = units["UN"].String()
	default:
		return uuid.Nil, core.Invalid(prefix+".unitId", "Escolha a unidade do produto.")
	}
	if given.CategoryID != nil {
		values["categoryId"] = given.CategoryID.String()
	}
	if given.BrandID != nil {
		values["brandId"] = given.BrandID.String()
	}
	if given.SalePrice != nil && strings.TrimSpace(*given.SalePrice) != "" {
		values["salePrice"] = strings.TrimSpace(*given.SalePrice)
	}
	if g := d.gtin(); g != nil && !barcodes[*g] {
		var busy bool
		if err := tx.Row("select exists (select 1 from product where tenant_id = $1 and barcode = $2)", tx.Tenant, *g).Scan(&busy); err != nil {
			return uuid.Nil, core.DBErr(err)
		}
		if !busy {
			values["barcode"] = *g
			barcodes[*g] = true
		}
	}
	if ncm := matching(ncmPattern, d.Prod.NCM); ncm != nil {
		values["ncm"] = *ncm
	}
	if cest := matching(cestPattern, d.Prod.CEST); cest != nil {
		values["cest"] = *cest
	}
	return createRecord(tx, caller, &registers.Product, values, prefix)
}

// importNote is POST /v1/purchase-receipts/import-nfe: the draft receipt of the note, with the
// products to create and the supplier when new, in one transaction → 201 with the receipt
func (h handlers) importNote(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.app.Start(c, "purchase_receipts.create")
	if err != nil {
		return err
	}
	var req importRequest
	if err := readXML(c, &req); err != nil {
		return err
	}
	n, err := readNote([]byte(req.XML))
	if err != nil {
		return err
	}
	// Each item of the note once, linked to a product or to be created
	given := map[int]*importItem{}
	for i := range req.Items {
		item := &req.Items[i]
		field := fmt.Sprintf("items[%d]", i)
		if item.Number < 1 || item.Number > len(n.inf.Det) || given[item.Number] != nil {
			return core.Invalid(field+".number", "Item da nota inválido ou repetido.")
		}
		if (item.ProductID == nil) == (item.NewProduct == nil) {
			return core.Invalid(field+".productId", "Escolha o produto do item ou marque para cadastrar.")
		}
		given[item.Number] = item
	}
	for number := 1; number <= len(n.inf.Det); number++ {
		if given[number] == nil {
			return core.Invalid("items", fmt.Sprintf("Falta o produto do item %d da nota.", number))
		}
	}
	creating := false
	for _, item := range req.Items {
		creating = creating || item.NewProduct != nil
	}
	if creating {
		if err := caller.Require("products.create"); err != nil {
			return err
		}
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	var existing string
	err = tx.Row(`select code from purchase_receipt where tenant_id = $1 and invoice_key = $2 and status <> 'cancelled' limit 1`,
		tenant, n.key).Scan(&existing)
	switch {
	case err == nil:
		return core.Conflict("nfe_already_received", fmt.Sprintf("Esta nota já está no recebimento %s.", existing))
	case !core.IsNoRows(err):
		return core.DBErr(err)
	}
	supplier, err := importSupplier(tx, caller, &req, n)
	if err != nil {
		return err
	}
	units := map[string]uuid.UUID{}
	rows, err := tx.Query(ctx, "select id, code from unit where tenant_id = $1", tenant)
	if err != nil {
		return core.DBErr(err)
	}
	for rows.Next() {
		var id uuid.UUID
		var code string
		if err := rows.Scan(&id, &code); err != nil {
			rows.Close()
			return core.DBErr(err)
		}
		units[strings.ToUpper(code)] = id
	}
	rows.Close()
	used, barcodes := map[string]bool{}, map[string]bool{}
	var items []any
	for number := 1; number <= len(n.inf.Det); number++ {
		d, item := n.inf.Det[number-1], given[number]
		index := slicesIndex(req.Items, item)
		field := fmt.Sprintf("items[%d]", index)
		quantity := amount(d.Prod.Quantity)
		if item.Quantity != nil && strings.TrimSpace(*item.Quantity) != "" {
			q, err := decimal.NewFromString(strings.TrimSpace(*item.Quantity))
			if err != nil || !q.IsPositive() {
				return core.Invalid(field+".quantity", "Quantidade inválida.")
			}
			quantity = q
		}
		quantity = quantity.Round(4)
		cost := unitCost(amount(d.Prod.Value), quantity)
		product := item.ProductID
		if item.NewProduct != nil {
			id, err := importProduct(tx, caller, d, item.NewProduct, cost, units, used, barcodes, field+".newProduct")
			if err != nil {
				return err
			}
			product = &id
		}
		row := map[string]any{"productId": product.String(), "description": limit(d.Prod.Description, 255),
			"quantity": quantity.String(), "unitCost": cost.String(), "discountAmount": amount(d.Prod.Discount).Round(2).String()}
		if lots, err := noteLots(tx, d, *product, quantity); err != nil {
			return err
		} else if lots != nil {
			row["lots"] = lots
		}
		if item.NewSalePrice != nil && strings.TrimSpace(*item.NewSalePrice) != "" {
			row["updateSalePrice"], row["newSalePrice"] = true, strings.TrimSpace(*item.NewSalePrice)
		}
		items = append(items, row)
	}
	freight, other := n.costs()
	values := map[string]any{"supplierId": supplier.String(), "invoiceNumber": limit(n.inf.Ide.Number, 20),
		"invoiceSeries": limit(n.inf.Ide.Series, 5), "invoiceKey": n.key, "freightAmount": freight.String(),
		"otherCosts": other.String(), "items": items}
	if date := n.issueDate(); date != nil {
		values["invoiceDate"] = *date
	}
	if req.WarehouseID != nil {
		values["warehouseId"] = req.WarehouseID.String()
	}
	if req.PaymentTermID != nil {
		values["paymentTermId"] = req.PaymentTermID.String()
	}
	if req.FinancialCategoryID != nil {
		values["financialCategoryId"] = req.FinancialCategoryID.String()
	}
	if req.GeneratePayable != nil {
		values["generatePayable"] = *req.GeneratePayable
	}
	if req.Notes != nil {
		values["notes"] = *req.Notes
	}
	id, err := createRecord(tx, caller, &Receipt, values, "receipt")
	if err != nil {
		// The fields of the receipt are those of the request
		var p *core.Problem
		if errors.As(err, &p) && len(p.Errors) > 0 {
			fields := map[string][]string{}
			for field, messages := range p.Errors {
				fields[strings.TrimPrefix(field, "receipt.")] = messages
			}
			return &core.Problem{Status: p.Status, Code: p.Code, Title: p.Title, Detail: p.Detail, Errors: fields}
		}
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	registers.Product.Hooks.AfterWrite(h.app)
	registers.Partner.Hooks.AfterWrite(h.app)
	view, err := core.Answer(ctx, h.app, caller, &Receipt, id)
	if err != nil {
		return err
	}
	return core.Created(c, view, core.OriginOf(c).Base()+"/v1/purchase-receipts/"+id.String())
}

func slicesIndex(items []importItem, item *importItem) int {
	for i := range items {
		if &items[i] == item {
			return i
		}
	}
	return -1
}

// noteLots are the lots of the item of the note (rastro) for a product tracked by lot, when
// they add to the quantity received; nil otherwise (the user gives them before confirming)
func noteLots(tx *core.Tx, d nfeDet, product uuid.UUID, quantity decimal.Decimal) ([]any, error) {
	if len(d.Prod.Lots) == 0 {
		return nil, nil
	}
	var tracking string
	err := tx.Row("select tracking from product where tenant_id = $1 and id = $2", tx.Tenant, product).Scan(&tracking)
	if err != nil && !core.IsNoRows(err) {
		return nil, core.DBErr(err)
	}
	if tracking != stock.TrackingLot {
		return nil, nil
	}
	lots := []any{}
	total := decimal.Zero
	for _, l := range d.Prod.Lots {
		q := amount(l.Quantity)
		if strings.TrimSpace(l.Number) == "" || !q.IsPositive() {
			return nil, nil
		}
		total = total.Add(q)
		lot := map[string]any{"code": limit(strings.TrimSpace(l.Number), 60), "quantity": q.Round(4).String()}
		if date := strings.TrimSpace(l.Expiration); len(date) >= 10 {
			lot["expirationDate"] = date[:10]
		}
		if date := strings.TrimSpace(l.Manufacturing); len(date) >= 10 {
			lot["manufacturingDate"] = date[:10]
		}
		lots = append(lots, lot)
	}
	if !total.Round(4).Equal(quantity.Round(4)) {
		return nil, nil
	}
	return lots, nil
}
