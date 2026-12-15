package fiscal

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The NF-e of a sale (11 §5), for the Simples Nacional and the MEI (CSOSN): the products of the
// sale with their discounts, the freight and the other expenses apportioned, the customer as
// the destinatário (required), the payments of the sale. The NF-e of the parts of a delivered
// service order (11 §11.1) is the same nota, with the share of the parts in the discount and the
// other expenses of the order, and the payments of its delivery. The series and the number are reserved
// in fiscal_settings in the transaction of the document; the number of a rejected NF-e (or of
// one the ACBr API refused) is used again, as the SEFAZ did not use it.

// goodsLine is a product of the sale as the NF-e needs it
type goodsLine struct {
	SKU, Description, Kind   string
	Unit, Barcode, NCM, CEST *string
	CFOP, CSOSN              *string
	Origin                   int16
	Quantity, UnitPrice      decimal.Decimal
	Gross, Discount          decimal.Decimal
	Freight, Other           decimal.Decimal
	// Tracking is the product's (none, serial, lot); Lots, the ones that left with the item (04 §6.3)
	Tracking string
	Lots     []nfeLot
}

// nfeLot is a lot or serial number of an item, with the dates of the lot (stock_lot)
type nfeLot struct {
	Code          string          `json:"code"`
	Quantity      decimal.Decimal `json:"quantity"`
	Expiration    *string         `json:"expirationDate"`
	Manufacturing *string         `json:"manufacturingDate"`
}

// lotsSQL is the lots of the item i (its lots jsonb) with the dates of the lot, as JSON
const lotsSQL = `coalesce((select json_agg(json_build_object('code', e->>'code', 'quantity', e->>'quantity',
		'expirationDate', coalesce(sl.expiration_date::text, e->>'expirationDate'),
		'manufacturingDate', coalesce(sl.manufacturing_date::text, e->>'manufacturingDate')) order by n)
		from jsonb_array_elements(i.lots) with ordinality as x(e, n)
		left join stock_lot sl on sl.tenant_id = i.tenant_id and sl.product_id = i.product_id and sl.code = e->>'code'), '[]')`

// scanLots reads the JSON of lotsSQL
func scanLots(raw []byte) ([]nfeLot, error) {
	var lots []nfeLot
	if err := json.Unmarshal(raw, &lots); err != nil {
		return nil, err
	}
	return lots, nil
}

type salePayment struct {
	Kind, Name    string
	Amount        decimal.Decimal
	Received      *decimal.Decimal
	Installments  int16
	Authorization *string
	Brand         *string
}

// destinatario is the customer: the partner and its address
type destinatario struct {
	PersonType, Name, IEIndicator   string
	Document, IE, Email, Phone      *string
	Street, Number, Compl, District *string
	City, IBGE, State, ZipCode      *string
}

type saleNFe struct {
	// "sales_order" or "service_order"
	Source                string
	Code, Status, Channel string
	Freight, Other        decimal.Decimal
	Notes                 *string
	HasTerm               bool
	Lines                 []goodsLine
	Payments              []salePayment
	Customer              *destinatario
}

func loadCustomer(ctx context.Context, q core.Querier, tenant string, id uuid.UUID) (*destinatario, error) {
	var d destinatario
	err := q.QueryRow(ctx, `select person_type, name, ie_indicator, document, state_registration, email, coalesce(phone, mobile)
		from partner where tenant_id = $1 and id = $2`, tenant, id).
		Scan(&d.PersonType, &d.Name, &d.IEIndicator, &d.Document, &d.IE, &d.Email, &d.Phone)
	if err != nil {
		return nil, core.DBErr(err)
	}
	err = q.QueryRow(ctx, `select street, number, complement, district, city, city_ibge_code, state, zip_code from partner_address
		where tenant_id = $1 and partner_id = $2 and country = 'BR'
		order by is_default desc, (kind = 'billing') desc, (kind = 'main') desc, created_at limit 1`, tenant, id).
		Scan(&d.Street, &d.Number, &d.Compl, &d.District, &d.City, &d.IBGE, &d.State, &d.ZipCode)
	if err != nil && !core.IsNoRows(err) {
		return nil, core.DBErr(err)
	}
	return &d, nil
}

func loadSaleNFe(ctx context.Context, q core.Querier, tenant string, id uuid.UUID) (*saleNFe, error) {
	var s saleNFe
	var customer *uuid.UUID
	err := q.QueryRow(ctx, `select code, status, channel, freight_amount, other_amount, notes, payment_term_id is not null,
		customer_id from sales_order where tenant_id = $1 and id = $2`, tenant, id).
		Scan(&s.Code, &s.Status, &s.Channel, &s.Freight, &s.Other, &s.Notes, &s.HasTerm, &customer)
	s.Source = "sales_order"
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	rows, err := q.Query(ctx, `select p.sku, i.description, p.kind, i.unit_code, p.barcode, p.ncm, p.cest, p.cfop_default,
		p.cst_csosn, p.origin, i.quantity, i.unit_price, round(i.quantity * i.unit_price, 2),
		i.discount_amount + i.apportioned_discount, p.tracking, `+lotsSQL+`
		from sales_order_item i join product p on p.tenant_id = i.tenant_id and p.id = i.product_id
		where i.tenant_id = $1 and i.sales_order_id = $2 order by i.line`, tenant, id)
	if err != nil {
		return nil, core.DBErr(err)
	}
	s.Lines, err = pgx.CollectRows(rows, func(row pgx.CollectableRow) (goodsLine, error) {
		var l goodsLine
		var lots []byte
		if err := row.Scan(&l.SKU, &l.Description, &l.Kind, &l.Unit, &l.Barcode, &l.NCM, &l.CEST, &l.CFOP, &l.CSOSN,
			&l.Origin, &l.Quantity, &l.UnitPrice, &l.Gross, &l.Discount, &l.Tracking, &lots); err != nil {
			return l, err
		}
		var err error
		l.Lots, err = scanLots(lots)
		return l, err
	})
	if err != nil {
		return nil, core.DBErr(err)
	}
	rows, err = q.Query(ctx, `select m.kind, m.name, p.amount, p.received_amount, p.installments, p.authorization_code,
		p.card_brand from sales_order_payment p join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id
		where p.tenant_id = $1 and p.sales_order_id = $2 order by p.created_at, p.id`, tenant, id)
	if err != nil {
		return nil, core.DBErr(err)
	}
	s.Payments, err = pgx.CollectRows(rows, func(row pgx.CollectableRow) (salePayment, error) {
		var p salePayment
		return p, row.Scan(&p.Kind, &p.Name, &p.Amount, &p.Received, &p.Installments, &p.Authorization, &p.Brand)
	})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if customer != nil {
		if s.Customer, err = loadCustomer(ctx, q, tenant, *customer); err != nil {
			return nil, err
		}
	}
	return &s, nil
}

// loadOrderNFe is a service order as its NF-e needs it: the parts (the items of kind product)
// with their discounts, the share of the parts in the discount and the other expenses of the
// order (the rest goes with the services, as the NFS-e takes it), the payments of the delivery
func loadOrderNFe(ctx context.Context, q core.Querier, tenant string, id uuid.UUID) (*saleNFe, error) {
	s := saleNFe{Source: "service_order"}
	var customer uuid.UUID
	var location string
	var products, services, discount decimal.Decimal
	err := q.QueryRow(ctx, `select code, status, service_location, subtotal_products, subtotal_services, discount_amount,
		other_amount, customer_notes, payment_term_id is not null, customer_id from service_order where tenant_id = $1 and id = $2`,
		tenant, id).Scan(&s.Code, &s.Status, &location, &products, &services, &discount, &s.Other, &s.Notes, &s.HasTerm, &customer)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	if location != "in_store" {
		s.Channel = "field"
	}
	partsShare := func(amount decimal.Decimal) decimal.Decimal {
		all := products.Add(services)
		if !amount.IsPositive() || !all.IsPositive() {
			return decimal.Zero
		}
		return amount.Sub(amount.Mul(services).Div(all).Round(2))
	}
	s.Other = partsShare(s.Other)
	rows, err := q.Query(ctx, `select p.sku, i.description, p.kind, u.code, p.barcode, p.ncm, p.cest, p.cfop_default,
		p.cst_csosn, p.origin, i.quantity, i.unit_price, round(i.quantity * i.unit_price, 2), i.discount_amount, p.tracking,
		`+lotsSQL+`
		from service_order_item i join product p on p.tenant_id = i.tenant_id and p.id = i.product_id
		left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
		where i.tenant_id = $1 and i.service_order_id = $2 and i.kind = 'product' order by i.line`, tenant, id)
	if err != nil {
		return nil, core.DBErr(err)
	}
	s.Lines, err = pgx.CollectRows(rows, func(row pgx.CollectableRow) (goodsLine, error) {
		var l goodsLine
		var lots []byte
		if err := row.Scan(&l.SKU, &l.Description, &l.Kind, &l.Unit, &l.Barcode, &l.NCM, &l.CEST, &l.CFOP, &l.CSOSN,
			&l.Origin, &l.Quantity, &l.UnitPrice, &l.Gross, &l.Discount, &l.Tracking, &lots); err != nil {
			return l, err
		}
		var err error
		l.Lots, err = scanLots(lots)
		return l, err
	})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if len(s.Lines) > 0 {
		apportion(partsShare(discount), s.Lines, func(l *goodsLine, v decimal.Decimal) { l.Discount = l.Discount.Add(v) })
	}
	rows, err = q.Query(ctx, `select m.kind, m.name, p.amount, p.received_amount, p.installments, p.authorization_code,
		p.card_brand from service_order_payment p join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id
		where p.tenant_id = $1 and p.service_order_id = $2 order by p.created_at, p.id`, tenant, id)
	if err != nil {
		return nil, core.DBErr(err)
	}
	s.Payments, err = pgx.CollectRows(rows, func(row pgx.CollectableRow) (salePayment, error) {
		var p salePayment
		return p, row.Scan(&p.Kind, &p.Name, &p.Amount, &p.Received, &p.Installments, &p.Authorization, &p.Brand)
	})
	if err != nil {
		return nil, core.DBErr(err)
	}
	if s.Customer, err = loadCustomer(ctx, q, tenant, customer); err != nil {
		return nil, err
	}
	return &s, nil
}

// label is the source of the nota in its notes: "Venda PV-000001", "OS OS-000001"
func (s *saleNFe) label() string {
	if s.Source == "service_order" {
		return "OS " + s.Code
	}
	return "Venda " + s.Code
}

func unprocessable(code, title, detail string) error {
	return core.NewProblem(http.StatusUnprocessableEntity, code, title, detail)
}

// gtin is the barcode when it is a GTIN (8, 12, 13 or 14 digits), else SEM GTIN
func gtin(barcode *string) string {
	b := digits.ReplaceAllString(str(barcode), "")
	switch len(b) {
	case 8, 12, 13, 14:
		return b
	}
	return "SEM GTIN"
}

// cfop is the one of the product, or the default of the settings; the first digit follows the
// destination (5 within the state, 6 to another)
func cfop(l *goodsLine, s *settings, interstate bool) string {
	c := digits.ReplaceAllString(str(l.CFOP), "")
	if len(c) != 4 {
		if interstate {
			return s.NFeCFOPInterstate
		}
		return s.NFeCFOPInternal
	}
	switch {
	case interstate && c[0] == '5':
		return "6" + c[1:]
	case !interstate && c[0] == '6':
		return "5" + c[1:]
	}
	return c
}

// icms is the group of the CSOSN of the product (102 when empty); 101 and 201 need the credit
// rate of the Simples, which the settings do not have yet
func icms(l *goodsLine) (map[string]any, bool) {
	csosn := strings.TrimSpace(str(l.CSOSN))
	switch csosn {
	case "", "102", "103", "300", "400":
		if csosn == "" {
			csosn = "102"
		}
		return map[string]any{"ICMSSN102": map[string]any{"orig": l.Origin, "CSOSN": csosn}}, true
	case "500":
		return map[string]any{"ICMSSN500": map[string]any{"orig": l.Origin, "CSOSN": csosn}}, true
	case "900":
		return map[string]any{"ICMSSN900": map[string]any{"orig": l.Origin, "CSOSN": csosn}}, true
	}
	return nil, false
}

// apportion splits amount between the lines by their totals; the last takes the cents
func apportion(amount decimal.Decimal, lines []goodsLine, set func(*goodsLine, decimal.Decimal)) {
	total := decimal.Zero
	for _, l := range lines {
		total = total.Add(l.Gross.Sub(l.Discount))
	}
	given := decimal.Zero
	for i := range lines {
		share := decimal.Zero
		switch {
		case i == len(lines)-1:
			share = amount.Sub(given)
		case total.IsPositive():
			share = amount.Mul(lines[i].Gross.Sub(lines[i].Discount)).DivRound(total, 2)
		}
		given = given.Add(share)
		set(&lines[i], share)
	}
}

// tPag is the code of the SEFAZ for a kind of payment method
var tPag = map[string]string{
	"cash": "01", "credit_card": "03", "debit_card": "04", "store_credit": "05", "bank_slip": "15",
	"pix": "17", "bank_transfer": "18", "voucher": "99", "other": "99",
}

// tBand is the code of a card brand, when the sale named it
var tBand = map[string]string{
	"visa": "01", "mastercard": "02", "master": "02", "amex": "03", "american express": "03", "sorocred": "04",
	"diners": "05", "elo": "06", "hipercard": "07", "aura": "08", "cabal": "09",
}

// payments are the detPag of the sale: its payments as they are when they add up to the nota
// (the cash given and the change), else in proportion to it (a sale with services)
func payments(sale *saleNFe, total decimal.Decimal) ([]any, decimal.Decimal) {
	if len(sale.Payments) == 0 {
		pay := map[string]any{"indPag": 0, "tPag": "99", "xPag": "Outros", "vPag": money(total)}
		if sale.HasTerm {
			pay = map[string]any{"indPag": 1, "tPag": "05", "vPag": money(total)}
		}
		return []any{pay}, decimal.Zero
	}
	sum := decimal.Zero
	for _, p := range sale.Payments {
		sum = sum.Add(p.Amount)
	}
	exact := sum.Equal(total)
	list := []any{}
	change, given := decimal.Zero, decimal.Zero
	for i, p := range sale.Payments {
		value := p.Amount
		if !exact {
			if i == len(sale.Payments)-1 {
				value = total.Sub(given)
			} else if sum.IsPositive() {
				value = p.Amount.Mul(total).DivRound(sum, 2)
			}
		}
		given = given.Add(value)
		if exact && p.Received != nil && p.Received.GreaterThan(p.Amount) {
			change = change.Add(p.Received.Sub(p.Amount))
			value = *p.Received
		}
		code := tPag[p.Kind]
		if code == "" {
			code = "99"
		}
		pay := map[string]any{"indPag": 0, "tPag": code, "vPag": money(value)}
		if p.Installments > 1 || p.Kind == "bank_slip" || p.Kind == "store_credit" {
			pay["indPag"] = 1
		}
		if code == "99" {
			// The SEFAZ asks the name of an other method
			name := strings.TrimSpace(p.Name)
			if core.Length(name) < 2 {
				name = "Outros"
			}
			pay["xPag"] = limit(name, 60)
		}
		if code == "03" || code == "04" || code == "17" {
			card := map[string]any{"tpIntegra": 2}
			if b := tBand[strings.ToLower(strings.TrimSpace(str(p.Brand)))]; b != "" {
				card["tBand"] = b
			}
			if a := strings.TrimSpace(str(p.Authorization)); a != "" {
				card["cAut"] = limit(a, 128)
			}
			pay["card"] = card
		}
		list = append(list, pay)
	}
	return list, change
}

// indPres is the presence of the buyer by the channel of the sale
func indPres(channel string) int {
	switch channel {
	case "online":
		return 2
	case "phone":
		return 3
	case "field":
		return 9
	}
	return 1
}

// simplesText is the legal text of the Simples Nacional (LC 123, art. 23) in the notes
const simplesText = "DOCUMENTO EMITIDO POR ME OU EPP OPTANTE PELO SIMPLES NACIONAL. NÃO GERA DIREITO A CRÉDITO FISCAL DE IPI."

// homologationName is the name of the destinatário that the SEFAZ requires in homologação
const homologationName = "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"

// dest is the customer of the sale: required, with its CPF or CNPJ and its full address
func dest(sale *saleNFe, environment string) (map[string]any, bool, error) {
	c := sale.Customer
	if c == nil {
		return nil, false, unprocessable("fiscal_customer_required", "Venda sem cliente",
			"A NF-e precisa de um cliente cadastrado, com CPF ou CNPJ e endereço. Informe o cliente na venda.")
	}
	document := notCNPJ.ReplaceAllString(strings.ToUpper(str(c.Document)), "")
	if document == "" {
		return nil, false, unprocessable("fiscal_customer_document", "Cliente sem CPF ou CNPJ",
			"Informe o CPF ou o CNPJ do cliente no cadastro para emitir a NF-e.")
	}
	if str(c.Street) == "" || str(c.District) == "" || str(c.City) == "" || str(c.IBGE) == "" || str(c.State) == "" {
		return nil, false, unprocessable("fiscal_customer_address", "Cliente sem endereço completo",
			"Complete o endereço do cliente no cadastro (logradouro, bairro, cidade com o código IBGE e UF) para emitir a NF-e.")
	}
	ie := digits.ReplaceAllString(str(c.IE), "")
	indicator := 9
	switch c.IEIndicator {
	case "contributor":
		indicator = 1
		if ie == "" {
			return nil, false, unprocessable("fiscal_customer_ie", "Cliente sem inscrição estadual",
				"O cliente é contribuinte do ICMS: informe a inscrição estadual no cadastro, ou mude o indicador da IE.")
		}
	case "exempt":
		indicator = 2
	}
	number := strings.TrimSpace(str(c.Number))
	if number == "" {
		number = "S/N"
	}
	address := map[string]any{"xLgr": limit(str(c.Street), 60), "nro": limit(number, 60), "xBairro": limit(str(c.District), 60),
		"cMun": str(c.IBGE), "xMun": limit(str(c.City), 60), "UF": str(c.State), "cPais": "1058", "xPais": "Brasil"}
	if zip := digits.ReplaceAllString(str(c.ZipCode), ""); zip != "" {
		address["CEP"] = zip
	}
	if compl := strings.TrimSpace(str(c.Compl)); compl != "" {
		address["xCpl"] = limit(compl, 60)
	}
	if phone := digits.ReplaceAllString(str(c.Phone), ""); len(phone) >= 10 {
		address["fone"] = phone
	}
	name := limit(c.Name, 60)
	if environment == "homologacao" {
		name = homologationName
	}
	d := map[string]any{"xNome": name, "enderDest": address, "indIEDest": indicator}
	if len(document) == 11 {
		d["CPF"] = document
	} else {
		d["CNPJ"] = document
	}
	if indicator == 1 {
		d["IE"] = ie
	}
	if email := strings.TrimSpace(str(c.Email)); email != "" && core.Length(email) <= 60 {
		d["email"] = email
	}
	return d, indicator == 1, nil
}

// nfeBody is the body of POST /nfe for the products of the sale; the amount is its vNF
// traceability is the rastro group of an item (04 §6.3, 11 §5): one entry per lot with its number
// (up to 20 characters), its quantity (3 decimals) and the dates of manufacture and expiration,
// both required by the layout. A serial number, or a lot without both dates or with a longer
// number, goes in the infAdProd of the item instead ("Lote L1 (2) val. 31/12/2026", "Nº de série
// SN1, SN2"), so the nota still says what left.
func traceability(l *goodsLine) ([]any, string) {
	if len(l.Lots) == 0 {
		return nil, ""
	}
	var rastro []any
	var serials, others []string
	for _, lot := range l.Lots {
		code := strings.TrimSpace(lot.Code)
		if code == "" {
			continue
		}
		if l.Tracking == "serial" {
			serials = append(serials, code)
			continue
		}
		if lot.Expiration != nil && lot.Manufacturing != nil && len([]rune(code)) <= 20 && len(rastro) < 500 {
			rastro = append(rastro, map[string]any{"nLote": code, "qLote": json.Number(lot.Quantity.Round(3).StringFixed(3)),
				"dFab": *lot.Manufacturing, "dVal": *lot.Expiration})
			continue
		}
		text := "Lote " + code + " (" + lot.Quantity.Round(4).String() + ")"
		if lot.Expiration != nil {
			text += " val. " + brDate(*lot.Expiration)
		}
		others = append(others, text)
	}
	var extra []string
	if len(serials) > 0 {
		extra = append(extra, "Nº de série "+strings.Join(serials, ", "))
	}
	if len(others) > 0 {
		extra = append(extra, strings.Join(others, "; "))
	}
	return rastro, strings.Join(extra, "; ")
}

// brDate is a day of the API (2026-12-31) as 31/12/2026
func brDate(day string) string {
	if len(day) < 10 {
		return day
	}
	return day[8:10] + "/" + day[5:7] + "/" + day[:4]
}

func nfeBody(id uuid.UUID, co *company, s *settings, sale *saleNFe, series, number int, tech *core.Settings,
	now time.Time) (map[string]any, decimal.Decimal, error) {
	return goodsBody(modelNFe, id, co, s, sale, series, number, tech, now)
}

// Models of the nota of goods
const (
	modelNFe  = 55
	modelNFCe = 65
)

// homologationItem is the description of the first item of an NFC-e that the SEFAZ requires in
// homologação
const homologationItem = "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"

// goodsBody is the body of POST /nfe (model 55) or POST /nfce (model 65, 11 §14) for the
// products of the sale; the amount is its vNF. The NFC-e is the nota of the consumer at the
// counter: within the state, consumidor final, the customer optional (only its CPF or CNPJ), the
// freight with the other expenses (modFrete 9) and the DANFE NFC-e.
func goodsBody(model int, id uuid.UUID, co *company, s *settings, sale *saleNFe, series, number int, tech *core.Settings,
	now time.Time) (map[string]any, decimal.Decimal, error) {
	environment := s.NFeEnvironment
	var destination map[string]any
	var contributor bool
	var err error
	if model == modelNFCe {
		environment = s.NFCeEnvironment
		destination = nfceDest(sale, environment)
	} else if destination, contributor, err = dest(sale, environment); err != nil {
		return nil, decimal.Zero, err
	}
	freight, other := sale.Freight, sale.Other
	if model == modelNFCe {
		freight, other = decimal.Zero, freight.Add(other)
	}
	noun := "NF-e"
	if model == modelNFCe {
		noun = "NFC-e"
	}
	var lines []goodsLine
	for _, l := range sale.Lines {
		if l.Kind == "product" {
			lines = append(lines, l)
		}
	}
	if len(lines) == 0 {
		what := "A venda não tem produtos"
		if sale.Source == "service_order" {
			what = "A OS não tem peças"
		}
		return nil, decimal.Zero, unprocessable("fiscal_no_products", "Sem produtos",
			what+": a "+noun+" é das mercadorias (os serviços vão na NFS-e).")
	}
	var problems []string
	for _, l := range lines {
		if len(digits.ReplaceAllString(str(l.NCM), "")) != 8 {
			problems = append(problems, l.SKU+": sem NCM")
		}
		if _, ok := icms(&l); !ok {
			problems = append(problems, l.SKU+": CSOSN "+str(l.CSOSN)+" não emitido (use 102, 103, 300, 400, 500 ou 900)")
		}
	}
	if len(problems) > 0 {
		return nil, decimal.Zero, unprocessable("fiscal_products", "Produtos sem os dados fiscais",
			"Complete o cadastro dos produtos para emitir a "+noun+": "+strings.Join(problems, "; ")+".")
	}
	apportion(freight, lines, func(l *goodsLine, v decimal.Decimal) { l.Freight = v })
	apportion(other, lines, func(l *goodsLine, v decimal.Decimal) { l.Other = v })
	interstate := model == modelNFe && !strings.EqualFold(str(sale.Customer.State), str(co.State))
	gross, discount := decimal.Zero, decimal.Zero
	det := []any{}
	for i, l := range lines {
		tax, _ := icms(&l)
		unit := strings.TrimSpace(str(l.Unit))
		if unit == "" {
			unit = "UN"
		}
		unit = limit(unit, 6)
		quantity := json.Number(l.Quantity.Round(4).String())
		price := json.Number(l.UnitPrice.String())
		description := limit(l.Description, 120)
		if model == modelNFCe && i == 0 && environment == Homologation {
			description = homologationItem
		}
		prod := map[string]any{"cProd": limit(l.SKU, 60), "cEAN": gtin(l.Barcode), "xProd": description,
			"NCM": digits.ReplaceAllString(str(l.NCM), ""), "CFOP": cfop(&l, s, interstate), "uCom": unit, "qCom": quantity,
			"vUnCom": price, "vProd": money(l.Gross), "cEANTrib": gtin(l.Barcode), "uTrib": unit, "qTrib": quantity,
			"vUnTrib": price, "indTot": 1}
		if cest := digits.ReplaceAllString(str(l.CEST), ""); len(cest) == 7 {
			prod["CEST"] = cest
		}
		if l.Discount.IsPositive() {
			prod["vDesc"] = money(l.Discount)
		}
		if l.Freight.IsPositive() {
			prod["vFrete"] = money(l.Freight)
		}
		if l.Other.IsPositive() {
			prod["vOutro"] = money(l.Other)
		}
		rastro, extra := traceability(&l)
		if len(rastro) > 0 {
			prod["rastro"] = rastro
		}
		zero := json.Number("0.00")
		item := map[string]any{"nItem": i + 1, "prod": prod, "imposto": map[string]any{
			"ICMS":   tax,
			"PIS":    map[string]any{"PISOutr": map[string]any{"CST": "49", "vBC": zero, "pPIS": zero, "vPIS": zero}},
			"COFINS": map[string]any{"COFINSOutr": map[string]any{"CST": "49", "vBC": zero, "pCOFINS": zero, "vCOFINS": zero}},
		}}
		if extra != "" {
			item["infAdProd"] = limit(extra, 500)
		}
		det = append(det, item)
		gross, discount = gross.Add(l.Gross), discount.Add(l.Discount)
	}
	total := gross.Sub(discount).Add(freight).Add(other)
	if !total.IsPositive() {
		return nil, total, unprocessable("fiscal_no_products", "Sem produtos", "Os produtos não têm valor.")
	}
	zero := json.Number("0.00")
	icmsTot := map[string]any{"vBC": zero, "vICMS": zero, "vICMSDeson": zero, "vFCP": zero, "vBCST": zero, "vST": zero,
		"vFCPST": zero, "vFCPSTRet": zero, "vProd": money(gross), "vFrete": money(freight), "vSeg": zero,
		"vDesc": money(discount), "vII": zero, "vIPI": zero, "vIPIDevol": zero, "vPIS": zero, "vCOFINS": zero,
		"vOutro": money(other), "vNF": money(total)}
	idDest := 1
	if interstate {
		idDest = 2
	}
	indFinal := 1
	if contributor {
		indFinal = 0
	}
	presence, printing := indPres(sale.Channel), 1
	if model == modelNFCe {
		presence, printing = nfcePresence(sale.Channel), 4
	}
	ibge := str(co.CityIbgeCode)
	uf, _ := strconv.Atoi(ibge[:2])
	ide := map[string]any{"cUF": uf, "natOp": limit(s.NFeOperationNature, 60), "mod": model, "serie": series, "nNF": number,
		"dhEmi": now.In(brt).Format("2006-01-02T15:04:05-07:00"), "tpNF": 1, "idDest": idDest, "cMunFG": ibge, "tpImp": printing,
		"tpEmis": 1, "finNFe": 1, "indFinal": indFinal, "indPres": presence, "procEmi": 0, "verProc": "decisao.net"}
	if presence != 1 && presence != 5 {
		ide["indIntermed"] = 0
	}
	detPag, change := payments(sale, total)
	pag := map[string]any{"detPag": detPag}
	if change.IsPositive() {
		pag["vTroco"] = money(change)
	}
	modFrete := 9
	if freight.IsPositive() {
		modFrete = 0
	}
	notes := []string{simplesText}
	if info := strings.TrimSpace(str(s.NFeAdditionalInfo)); info != "" {
		notes = append(notes, info)
	}
	if n := strings.TrimSpace(str(sale.Notes)); n != "" {
		notes = append(notes, n)
	}
	notes = append(notes, sale.label())
	inf := map[string]any{"versao": "4.00", "ide": ide, "emit": map[string]any{"CNPJ": co.ID, "CRT": CRT(co.TaxRegime)},
		"det": det, "total": map[string]any{"ICMSTot": icmsTot},
		"transp": map[string]any{"modFrete": modFrete}, "pag": pag,
		"infAdic": map[string]any{"infCpl": limit(strings.Join(notes, " | "), 5000)}}
	if destination != nil {
		inf["dest"] = destination
	}
	if tech.FiscalTechCNPJ != "" && tech.FiscalTechContact != "" && tech.FiscalTechEmail != "" && tech.FiscalTechPhone != "" {
		inf["infRespTec"] = map[string]any{"CNPJ": tech.FiscalTechCNPJ, "xContato": limit(tech.FiscalTechContact, 60),
			"email": limit(tech.FiscalTechEmail, 60), "fone": digits.ReplaceAllString(tech.FiscalTechPhone, "")}
	}
	return map[string]any{"ambiente": environment, "referencia": id.String(), "infNFe": inf}, total, nil
}

// nfcePresence is the presence of the buyer in an NFC-e: at the counter (1), or out of the store
// (5); a sale online or by phone has no NFC-e (nfceChannels)
func nfcePresence(channel string) int {
	if channel == "field" {
		return 5
	}
	return 1
}

// nfceChannels are the channels of a sale that take an NFC-e: the buyer is present
var nfceChannels = map[string]bool{"counter": true, "pos": true, "mobile": true, "desktop": true, "field": true}

// nfceDest is the consumer of an NFC-e, optional: only with its CPF or CNPJ (the name with it,
// the address when complete); never a contributor of the ICMS (indIEDest 9)
func nfceDest(sale *saleNFe, environment string) map[string]any {
	c := sale.Customer
	if c == nil {
		return nil
	}
	document := notCNPJ.ReplaceAllString(strings.ToUpper(str(c.Document)), "")
	if len(document) != 11 && len(document) != 14 {
		return nil
	}
	name := limit(c.Name, 60)
	if environment == Homologation {
		name = homologationName
	}
	d := map[string]any{"xNome": name, "indIEDest": 9}
	if len(document) == 11 {
		d["CPF"] = document
	} else {
		d["CNPJ"] = document
	}
	if str(c.Street) != "" && str(c.District) != "" && str(c.City) != "" && str(c.IBGE) != "" && str(c.State) != "" {
		number := strings.TrimSpace(str(c.Number))
		if number == "" {
			number = "S/N"
		}
		address := map[string]any{"xLgr": limit(str(c.Street), 60), "nro": limit(number, 60), "xBairro": limit(str(c.District), 60),
			"cMun": str(c.IBGE), "xMun": limit(str(c.City), 60), "UF": str(c.State), "cPais": "1058", "xPais": "Brasil"}
		if zip := digits.ReplaceAllString(str(c.ZipCode), ""); zip != "" {
			address["CEP"] = zip
		}
		d["enderDest"] = address
	}
	if email := strings.TrimSpace(str(c.Email)); email != "" && core.Length(email) <= 60 {
		d["email"] = email
	}
	return d
}

// reserveNumber is the number of the next NF-e, with the settings locked: the lowest one of a
// rejected NF-e (or of one the ACBr API refused, never sent) not used since nor inutilized (11
// §11.4), else the next one
func reserveNumber(ctx context.Context, tx *core.Tx, tenant string, s *settings, kind string) (int, error) {
	model, environment, series := modelNFe, s.NFeEnvironment, s.NFeSeries
	if kind == "nfce" {
		model, environment, series = modelNFCe, s.NFCeEnvironment, s.NFCeSeries
	}
	var number int
	err := tx.QueryRow(ctx, `select d.number::int from fiscal_document d
		where d.tenant_id = $1 and d.kind = $4 and d.environment = $2 and d.series = $3
		and (d.status = 'rejected' or (d.status = 'error' and d.acbr_id is null and not d.messages @> '[{"codigo": "timeout"}]'))
		and not exists (select 1 from fiscal_document o where o.tenant_id = d.tenant_id and o.kind = d.kind
			and o.environment = d.environment and o.series = d.series and o.number = d.number
			and o.status not in ('rejected', 'error'))
		and not exists (select 1 from fiscal_event e where e.tenant_id = d.tenant_id and e.kind = 'inutilization'
			and e.model = $5 and e.environment = d.environment and e.series::text = d.series and e.status in ('pending', 'registered')
			and d.number::int between e.number_start and e.number_end)
		order by d.number::int limit 1`, tenant, environment, strconv.Itoa(int(series)), kind, model).Scan(&number)
	if err == nil {
		return number, nil
	}
	if !core.IsNoRows(err) {
		return 0, core.DBErr(err)
	}
	column := kind + "_next_number_homologacao"
	number = int(s.NFeNextNumberHomologacao)
	switch {
	case kind == "nfce" && environment == Production:
		column, number = "nfce_next_number_producao", int(s.NFCeNextNumberProducao)
	case kind == "nfce":
		number = int(s.NFCeNextNumberHomologacao)
	case environment == Production:
		column, number = "nfe_next_number_producao", int(s.NFeNextNumberProducao)
	}
	return number, tx.X("update fiscal_settings set "+column+" = $2 where tenant_id = $1", tenant, number+1)
}

// nfeMissing are the codes of missing (GET /fiscal/settings) that stop an NF-e
var nfeMissing = map[string]string{
	"email": "o e-mail da empresa", "address": "o endereço completo da empresa",
	"stateRegistration": "a inscrição estadual", "taxRegime": "o regime Simples Nacional ou MEI",
	"certificate": "o certificado digital", "certificateExpired": "um certificado digital dentro da validade",
}

// nfeSource is what differs between the NF-e of a sale and the one of the parts of an order
type nfeSource struct {
	Table, Status, Exists string
	Load                  func(context.Context, core.Querier, string, uuid.UUID) (*saleNFe, error)
}

var nfeSources = map[string]nfeSource{
	"sales_order": {Table: "sales_order", Status: "completed", Load: loadSaleNFe,
		Exists: "A venda já tem uma NF-e emitida ou em processamento."},
	"service_order": {Table: "service_order", Status: "delivered", Load: loadOrderNFe,
		Exists: "A OS já tem uma NF-e emitida ou em processamento."},
}

// issueNFe is POST /v1/sales-orders/{id}/nfe (the products of a completed sale) and
// POST /v1/service-orders/{id}/nfe (the parts of a delivered order). 202 with the document:
// pending, or final if the ACBr API answered so.
func (h *handlers) issueNFe(c fiber.Ctx, source string) error {
	return h.issueGoods(c, source, "nfe")
}

// nfceMissing are the codes of missing that stop an NFC-e
var nfceMissing = nfeMissing

// issueNFCe is POST /v1/sales-orders/{id}/nfce (11 §14): the NFC-e of a completed sale at the
// counter, the PDV or out of the store
func (h *handlers) issueNFCe(c fiber.Ctx) error {
	return h.issueGoods(c, "sales_order", "nfce")
}

// issueGoods issues the nota of goods (kind nfe or nfce) of a source. A sale has one of them
// alive: an NF-e or an NFC-e.
func (h *handlers) issueGoods(c fiber.Ctx, source, kind string) error {
	ctx := c.Context()
	src := nfeSources[source]
	noun, model, list := "NF-e", modelNFe, nfeMissing
	if kind == "nfce" {
		noun, model, list = "NFC-e", modelNFCe, nfceMissing
	}
	caller, tenant, id, err := h.app.StartWithID(c, "fiscal.issue", "id")
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var req issueRequest
	if err := body.ParseOptional(&req); err != nil {
		return err
	}
	if req.Contingency != nil && kind != "nfce" {
		return core.Invalid("contingency", "A contingência off-line é da NFC-e.")
	}
	// The sale or the order of another company is not found, before anything else is said
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var found bool
		err := q.QueryRow(ctx, "select true from "+src.Table+" where tenant_id = $1 and id = $2", tenant, id).Scan(&found)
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
	if (kind == "nfe" && !s.NFeEnabled) || (kind == "nfce" && !s.NFCeEnabled) {
		return notReady("A emissão de " + noun + " não está ligada em Configurações › Fiscal.")
	}
	var lacks []string
	for _, m := range missing(co, s, time.Now()) {
		if text, ok := list[m]; ok {
			lacks = append(lacks, text)
		}
	}
	if len(lacks) > 0 {
		return notReady("Para emitir a " + noun + ", falta " + strings.Join(lacks, ", ") + ". Complete em Configurações › Fiscal.")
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
	// The settings locked: the numbers of two NF-e at the same time do not clash
	if s, err = load(ctx, tx, tenant, true); err != nil {
		return err
	}
	sale, err := src.Load(ctx, tx, tenant, id)
	if err != nil {
		return err
	}
	if sale.Status != src.Status {
		return core.InvalidStatus(sale.Status, "emitir a "+noun+" de")
	}
	if kind == "nfce" && !nfceChannels[sale.Channel] {
		return unprocessable("fiscal_nfce_channel", "Venda não presencial",
			"A NFC-e é da venda com o consumidor presente (balcão, PDV ou fora da loja): emita a NF-e desta venda.")
	}
	// One nota of goods per sale: an NF-e or an NFC-e
	var live string
	err = tx.QueryRow(ctx, `select kind from fiscal_document where tenant_id = $1 and source_type = $3
		and source_id = $2 and kind in ('nfe', 'nfce') and status in ('pending', 'authorized', 'cancelling') limit 1`,
		tenant, id, source).Scan(&live)
	if err != nil && !core.IsNoRows(err) {
		return core.DBErr(err)
	}
	if live == "nfe" || (live != "" && kind == "nfe") {
		return core.Conflict("fiscal_document_exists", src.Exists)
	}
	if live == "nfce" {
		return core.Conflict("fiscal_document_exists", "A venda já tem uma NFC-e emitida ou em processamento.")
	}
	if err := checkPlan(ctx, tx, tenant); err != nil {
		return err
	}
	series, environment := s.NFeSeries, s.NFeEnvironment
	if kind == "nfce" {
		series, environment = s.NFCeSeries, s.NFCeEnvironment
	}
	// The NFC-e off-line of a PDV (11 §14.6): its series, number and key; issued again after a
	// rejection, the same ones, as printed
	var cont *contingency
	err = nil
	if kind == "nfce" && req.Contingency != nil {
		cont, err = readContingency(ctx, tx, co, req.Contingency, tx.Now)
	} else if kind == "nfce" {
		cont, err = lastContingency(ctx, tx, id)
	}
	if err != nil {
		return err
	}
	var number int
	issued := tx.Now
	if cont != nil {
		var inutilized bool
		if err := tx.QueryRow(ctx, `select exists (select 1 from fiscal_event where tenant_id = $1 and kind = 'inutilization'
			and model = 65 and environment = $2 and series = $3 and status in ('pending', 'registered')
			and $4 between number_start and number_end)`, tenant, environment, cont.Series, cont.Number).Scan(&inutilized); err != nil {
			return core.DBErr(err)
		}
		if inutilized {
			return unprocessable("fiscal_number_inutilized", "Número inutilizado",
				fmt.Sprintf("O número %d da série %d foi inutilizado.", cont.Number, cont.Series))
		}
		if _, cont.ConsultURL, err = stationURLs(ctx, tx, tenant, environment); err != nil {
			return err
		}
		series, number, issued = int16(cont.Series), cont.Number, cont.IssuedAt
	} else if number, err = reserveNumber(ctx, tx, tenant, s, kind); err != nil {
		return err
	}
	request, amount, err := goodsBody(model, docID, co, s, sale, int(series), number, h.app.Settings, issued)
	if err != nil {
		return err
	}
	var key *string
	var kept any // the contingency, or SQL null (a nil pointer would be the JSON null)
	if cont != nil {
		inContingency(request, cont)
		key, kept = &cont.AccessKey, cont
	}
	requestJSON, err := json.Marshal(request)
	if err != nil {
		return err
	}
	err = tx.X(`insert into fiscal_document (tenant_id, id, kind, environment, source_type, source_id, source_code, status,
		series, number, customer_name, amount, request, next_check_at, created_at, created_by, updated_at, updated_by,
		access_key, contingency)
		values ($1, $2, $14, $3, $13, $4, $5, 'pending', $6, $7, $8, $9, $10, $11, $11, $12, $11, $12, $15, $16)`,
		tenant, docID, environment, id, sale.Code, strconv.Itoa(int(series)), strconv.Itoa(number),
		customerName(sale), amount, requestJSON, tx.Now, caller.UserID, source, kind, key, kept)
	if errors.Is(err, core.ErrConflict) && cont != nil {
		return core.Conflict("fiscal_number_used", fmt.Sprintf("O número %d da série %d já tem outra NFC-e.", cont.Number, cont.Series))
	}
	if errors.Is(err, core.ErrConflict) {
		return core.Conflict("fiscal_document_exists", src.Exists)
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

func customerName(sale *saleNFe) *string {
	if sale.Customer == nil {
		return nil
	}
	return &sale.Customer.Name
}

// ---- following an NF-e

// nfeStatus is the status of the document for the one of the ACBr API
func nfeStatus(status string) string {
	switch status {
	case "autorizado", "encerrado":
		return Authorized
	case "rejeitado":
		return Rejected
	case "denegado":
		return Denied
	case "cancelado":
		return Cancelled
	case "erro":
		return Failed
	}
	return Pending
}

func (d *document) applyNFe(n *NFe, now time.Time) {
	if n.ID != "" {
		d.ACBrID = &n.ID
	}
	before := d.Status
	d.Status = nfeStatus(n.Status)
	if n.Key != "" {
		d.AccessKey = &n.Key
	}
	if n.Series > 0 {
		series := strconv.Itoa(n.Series)
		d.Series = &series
	}
	if n.Number > 0 {
		number := strconv.Itoa(n.Number)
		d.Number = &number
	}
	if t, err := time.Parse(time.RFC3339, n.IssuedAt); err == nil {
		d.IssuedAt = &t
	}
	if messages := n.Authorization.Messages(); messages != nil {
		d.Messages = messages
	}
	if d.Status == Authorized && before != Authorized {
		d.AuthorizedAt = &now
		if d.Contingency != nil && n.Key != "" && n.Key != d.Contingency.AccessKey {
			d.Messages = append(d.Messages, contingencyKeyMessage)
		}
	}
	if d.Status == Cancelled && d.CancelledAt == nil {
		d.CancelledAt = &now
	}
}

func (d *document) applyNFeCancellation(e *Event, now time.Time) {
	if messages := e.Messages(); messages != nil {
		d.Messages = messages
	}
	switch e.Status {
	case "registrado":
		d.Status, d.CancelledAt = Cancelled, &now
	case "rejeitado", "erro":
		d.Status, d.CancelRequested, d.CancelReason = Authorized, nil, nil
	}
}

// checkNFe is check for an NF-e: the first sending, the nota, its cancellation
func (h *handlers) checkNFe(ctx context.Context, d *document, now time.Time) error {
	switch {
	case d.Status == Pending && d.ACBrID == nil:
		n, err := h.acbr.IssueNFe(ctx, d.Kind, d.Request)
		if err != nil {
			return err
		}
		d.applyNFe(n, now)
	case d.Status == Pending:
		n, err := h.acbr.NFe(ctx, d.Kind, *d.ACBrID)
		if err != nil {
			return err
		}
		d.applyNFe(n, now)
	default:
		e, err := h.acbr.NFeCancellation(ctx, d.Kind, *d.ACBrID)
		if err != nil {
			return err
		}
		d.applyNFeCancellation(e, now)
	}
	return nil
}
