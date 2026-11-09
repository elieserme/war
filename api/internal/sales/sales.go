// Package sales is the sales (04 §8, §11.1, §11.3): draft, quote, confirmed (stock
// reserved), completed (stock out, money in) or cancelled/expired. Items and payments change
// while draft, quote or confirmed (the reservation follows); POST with "complete": true
// creates and completes it at once (POS, mobile). Without sales.view_all a seller only sees
// their own sales. Cash sessions and the printed sale are here too.
package sales

import (
	"context"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
	"decisao/internal/stock"
)

const (
	ViewAll  = "sales.view_all"
	ViewCost = "products.view_cost"
	// Until the company settings exist (02 §11)
	QuoteValidityDays = 15
	CancelWindowDays  = 7
)

var (
	MaxDiscountPercentWithoutApproval = decimal.NewFromInt(10)
	editable                          = []string{"draft", "quote", "confirmed"}
	moneyRules                        = []core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	optionalMoney                     = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	percentRules                      = []core.Rule{core.DecimalMin("0", true), core.DecimalMax("100", true), core.DigitsRule(3, 4)}
)

var Order = core.Spec{
	Entity:     "SalesOrder",
	Table:      "sales_order",
	Permission: "sales",
	Body:       []core.BodyField{{Name: "complete", Kind: core.Bool, Doc: "No POST: conclui a venda com os pagamentos"}},
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// PV-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("channel", "channel", core.Text).With(core.NotNull, core.Pattern("counter|pos|mobile|phone|online|field")).Or("counter"),
		// On create draft (default) or quote; afterwards changed by the actions only
		core.F("status", "status", core.Text).With(core.Pattern("draft|quote|confirmed|completed|cancelled|expired")).Or("draft"),
		// null: the final consumer
		core.F("customerId", "customer_id", core.UUID),
		core.F("customerName", "customer_name", core.Text).With(core.Max(255)),
		core.F("customerDocument", "customer_document", core.Text).
			With(core.PatternMsg("[0-9]{11}|[0-9]{14}", "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.")),
		core.F("storeId", "store_id", core.UUID).With(core.NotNull),
		// The default warehouse of the store when not given
		core.F("warehouseId", "warehouse_id", core.UUID),
		// The user who creates it when not given
		core.F("sellerId", "seller_id", core.UUID),
		core.F("cashSessionId", "cash_session_id", core.UUID).In(core.ReadOnly),
		// When the sale comes from a service order
		core.F("serviceOrderId", "service_order_id", core.UUID).In(core.ReadOnly),
		core.F("issueDate", "issue_date", core.DateKind).Today(),
		// Of a quote: 15 days after it when not given
		core.F("validUntil", "valid_until", core.DateKind),
		core.F("deliveryDate", "delivery_date", core.DateKind),
		core.F("paymentTermId", "payment_term_id", core.UUID),
		// Σ round2(quantity × unitPrice)
		core.Dec("subtotal", "subtotal", 2).In(core.ReadOnly).Value("0.00"),
		// General discount in percent of the items' total; gives generalDiscountAmount when set
		core.Dec("discountPercent", "discount_percent", 4).With(percentRules...).Value("0.0000"),
		// General discount (beyond the items'), apportioned between them
		core.Dec("generalDiscountAmount", "general_discount_amount", 2).With(optionalMoney...).Value("0.00"),
		// Σ discount of the items + general discount
		core.Dec("discountAmount", "discount_amount", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("freightAmount", "freight_amount", 2).With(moneyRules...).Or("0.00"),
		core.Dec("otherAmount", "other_amount", 2).With(moneyRules...).Or("0.00"),
		// subtotal − discountAmount + freightAmount + otherAmount
		core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
		// Σ quantity × unitCost, for the margin; null in the answer without products.view_cost
		core.Dec("totalCost", "total_cost", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("paidAmount", "paid_amount", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("changeAmount", "change_amount", 2).In(core.ReadOnly).Value("0.00"),
		core.F("shippingAddress", "shipping_address", core.JSONKind),
		// Printed on the document
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
		core.F("internalNotes", "internal_notes", core.Text).With(core.Max(5000)),
		core.F("approvedDiscountBy", "approved_discount_by", core.UUID).In(core.ReadOnly),
		core.F("confirmedAt", "confirmed_at", core.InstantKind).In(core.ReadOnly),
		core.F("completedAt", "completed_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelledAt", "cancelled_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelReason", "cancel_reason", core.Text).In(core.ReadOnly),
	},
	// On create, "complete": true (write only) completes the sale with its payments
	Children: []core.Child{
		{
			Name: "items", Table: "sales_order_item", ParentColumn: "sales_order_id", Order: "line, id",
			Fields: []core.Field{
				core.F("line", "line", core.SmallInt).In(core.ReadOnly).Value(0),
				core.F("productId", "product_id", core.UUID).With(core.NotNull),
				// Snapshot of the product name when blank
				core.F("description", "description", core.Text).With(core.Max(255)),
				core.F("unitCode", "unit_code", core.Text).In(core.ReadOnly),
				core.Dec("quantity", "quantity", 4).With(core.NotNull, core.DecimalMin("0", false), core.DigitsRule(11, 4)),
				// The current price of the product (the promotion while it runs) when not given
				core.Dec("unitPrice", "unit_price", 2).With(optionalMoney...),
				// Gives discountAmount when set
				core.Dec("discountPercent", "discount_percent", 4).With(percentRules...).Value("0.0000"),
				core.Dec("discountAmount", "discount_amount", 2).With(optionalMoney...).Value("0.00"),
				// Share of the general discount of the order (04 §11.1)
				core.Dec("apportionedDiscount", "apportioned_discount", 2).In(core.ReadOnly).Value("0.00"),
				// round2(quantity × unitPrice) − discountAmount
				core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
				// Average cost when the sale was completed
				core.Dec("unitCost", "unit_cost", 4).In(core.ReadOnly).Value("0.0000"),
				core.Dec("commissionPercent", "commission_percent", 4).With(percentRules...).Or("0.0000"),
				core.F("notes", "notes", core.Text).With(core.Max(5000)),
			},
			Rules: []core.Rule{core.NotEmpty, core.Max(500)},
		},
		{
			Name: "payments", Table: "sales_order_payment", ParentColumn: "sales_order_id", Order: "id",
			Fields: []core.Field{
				core.F("paymentMethodId", "payment_method_id", core.UUID).With(core.NotNull),
				core.Dec("amount", "amount", 2).With(core.NotNull, core.DecimalMin("0", false), core.DigitsRule(13, 2)),
				core.F("installments", "installments", core.SmallInt).With(core.NotNull, core.Min(1), core.MaxValue(48)).Value(1),
				// Cash handed over: the change is receivedAmount - amount
				core.Dec("receivedAmount", "received_amount", 2).With(optionalMoney...),
				core.F("authorizationCode", "authorization_code", core.Text).With(core.Max(60)),
				core.F("cardBrand", "card_brand", core.Text).With(core.Max(30)),
				core.F("pixTxid", "pix_txid", core.Text).With(core.Max(100)),
				// First due date of a receivable (store credit, bank slip); 30 days after the
				// sale when not given
				core.F("firstDueDate", "first_due_date", core.DateKind),
				core.F("notes", "notes", core.Text).With(core.Max(1000)),
			},
			Rules: []core.Rule{core.Max(20)},
		},
	},
	Search: []string{"code", "customerName", "customerDocument"},
	Extra:  []string{"dateFrom", "dateTo"},
	Hooks:  orderHooks{},
}

func items() *core.Child         { return &Order.Children[0] }
func PaymentsChild() *core.Child { return &Order.Children[1] }

func dec(v any) decimal.Decimal { d, _ := v.(decimal.Decimal); return d }

func uuidOf(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

func status(record *core.Record) string { s, _ := record.Text("status"); return s }

// Lines are the stock lines of the items
func Lines(order *core.Record) []stock.Line {
	child := items()
	var lines []stock.Line
	for _, row := range order.Children[0] {
		quantity := dec(row.Get(child, "quantity"))
		lines = append(lines, stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity))
	}
	return lines
}

func warehouse(order *core.Record) uuid.UUID { id, _ := order.UUIDOf("warehouseId"); return id }

func Reserve(tx *core.Tx, order *core.Record) error {
	return stock.Reserve(tx, warehouse(order), Lines(order))
}

func Release(tx *core.Tx, order *core.Record) error {
	return stock.Release(tx, warehouse(order), Lines(order))
}

// PaymentsOf are the payments of the payments child of a record
func PaymentsOf(rows []core.ChildRecord) []Payment {
	child := PaymentsChild()
	var payments []Payment
	for _, row := range rows {
		installments, ok := row.Get(child, "installments").(int64)
		if !ok {
			installments = 1
		}
		p := Payment{Method: uuidOf(row.Get(child, "paymentMethodId")), Amount: dec(row.Get(child, "amount")),
			Installments: installments}
		if d, ok := row.Get(child, "receivedAmount").(decimal.Decimal); ok {
			p.Received = &d
		}
		if d, ok := row.Get(child, "firstDueDate").(core.Date); ok {
			p.FirstDueDate = &d
		}
		payments = append(payments, p)
	}
	return payments
}

func chargeOf(order *core.Record) *Charge {
	code, _ := order.Text("code")
	store, _ := order.UUIDOf("storeId")
	issue, ok := order.Get("issueDate").(core.Date)
	if !ok {
		issue = core.Date{Time: core.Today()}
	}
	return &Charge{SourceType: "sales_order", SourceID: order.Id(), Label: "Venda " + code,
		Customer: uuidOf(order.Get("customerId")), Store: store, IssueDate: issue,
		PaymentTerm: uuidOf(order.Get("paymentTermId")), Total: dec(order.Get("total")),
		CategoryCode: finance.SalesCategory}
}

func quoteExpired(order *core.Record) error {
	valid, ok := order.Get("validUntil").(core.Date)
	if ok && status(order) == "quote" && valid.Before(core.Today()) {
		return core.Conflict("quote_expired", fmt.Sprintf("O orçamento venceu em %s.", core.FormatDate(valid.Time)))
	}
	return nil
}

// Complete completes the sale with its payments (charges): the stock goes out at the average
// cost, and each payment becomes a receivable of the sale
func Complete(tx *core.Tx, order *core.Record, wasConfirmed bool) error {
	if err := quoteExpired(order); err != nil {
		return err
	}
	charge := chargeOf(order)
	payments := PaymentsOf(order.Children[1])
	checked, err := CheckPayments(tx, charge, payments)
	if err != nil {
		return err
	}
	order.Set("changeAmount", checked.Change)
	if checked.Session != nil {
		order.Set("cashSessionId", checked.Session.ID)
	} else {
		order.Set("cashSessionId", nil)
	}
	if wasConfirmed {
		if err := Release(tx, order); err != nil {
			return err
		}
	}
	moved, err := stock.MoveLines(tx, warehouse(order), stock.Out, stock.SourceOf("sale", "sales_order", order.Id()), Lines(order), false)
	if err != nil {
		return err
	}
	child := items()
	totalCost := decimal.Zero
	for i, m := range moved {
		row := &order.Children[0][i]
		var unitCost decimal.Decimal
		if m != nil {
			unitCost = m.UnitCost
		} else {
			err := tx.Row("select average_cost from product where id = $1", row.Get(child, "productId")).Scan(&unitCost)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
		}
		totalCost = totalCost.Add(dec(row.Get(child, "quantity")).Mul(unitCost))
		row.Set(child, "unitCost", unitCost.Round(4))
	}
	order.Set("totalCost", totalCost.Round(2))
	if err := Collect(tx, charge, payments, checked); err != nil {
		return err
	}
	order.Set("paidAmount", dec(order.Get("total")).Round(2))
	order.Set("status", "completed")
	order.Set("completedAt", tx.Now)
	return nil
}

// cancelCompleted cancels a completed sale within the window: the goods come back at the cost
// they left with, the money paid at once is reversed and the titles are cancelled. A
// receivable already (partly) paid stops it: reverse its settlements first.
func cancelCompleted(tx *core.Tx, order *core.Record) error {
	if completed, ok := order.Get("completedAt").(time.Time); ok && completed.Add(CancelWindowDays*24*time.Hour).Before(core.Now()) {
		return core.Conflict("cancel_window", fmt.Sprintf("A venda só pode ser cancelada até %d dias depois de concluída.", CancelWindowDays))
	}
	code, _ := order.Text("code")
	if err := Undo(tx, "sales_order", order.Id(), "Cancelamento da venda "+code); err != nil {
		return err
	}
	child := items()
	back := Lines(order)
	for i := range back {
		if cost, ok := order.Children[0][i].Get(child, "unitCost").(decimal.Decimal); ok {
			back[i].UnitCost = &cost
		}
	}
	_, err := stock.MoveLines(tx, warehouse(order), stock.In, stock.SourceOf("sale_return", "sales_order", order.Id()), back, false)
	return err
}

func percentOf(value, percent decimal.Decimal) decimal.Decimal {
	return value.Mul(percent).Shift(-2).Round(2)
}

type soldProduct struct {
	sku, name              string
	active, allowFraction  bool
	unitCode               *string
	salePrice              decimal.Decimal
	promoPrice             decimal.NullDecimal
	promoStarts, promoEnds *time.Time
}

// currentPrice is the promotional price while it runs, else the sale price
func (p *soldProduct) currentPrice() decimal.Decimal {
	now := core.Now()
	if p.promoPrice.Valid && (p.promoStarts == nil || !p.promoStarts.After(now)) && (p.promoEnds == nil || p.promoEnds.After(now)) {
		return p.promoPrice.Decimal
	}
	return p.salePrice
}

func blank(v any) bool {
	s, ok := v.(string)
	return !ok || strings.TrimSpace(s) == ""
}

// Compute is the totals of a sale (04 §11.1), always by the server: item total =
// round2(quantity × unit price) − discount (the percent gives the discount); the general
// discount (percent of the items' total, or an amount) is apportioned between the items by
// their totals, the last taking the cents; total = subtotal − discounts + freight + other.
// Fills the snapshot of each product (description, unit, current price).
func Compute(tx *core.Tx, order *core.Record) error {
	child := items()
	subtotal, itemsDiscount, itemsTotal := decimal.Zero, decimal.Zero, decimal.Zero
	for i := range order.Children[0] {
		field := fmt.Sprintf("items[%d]", i)
		row := &order.Children[0][i]
		id := uuidOf(row.Get(child, "productId"))
		if id == nil {
			return core.Invalid(field+".productId", "Produto não encontrado.")
		}
		var p soldProduct
		err := tx.Row(`select p.sku, p.name, p.active, p.allow_fraction, u.code, p.sale_price, p.promo_price,
			p.promo_starts_at, p.promo_ends_at from product p left join unit u on u.id = p.unit_id where p.id = $1`, *id).
			Scan(&p.sku, &p.name, &p.active, &p.allowFraction, &p.unitCode, &p.salePrice, &p.promoPrice, &p.promoStarts, &p.promoEnds)
		if core.IsNoRows(err) {
			return core.Invalid(field+".productId", "Produto não encontrado.")
		}
		if err != nil {
			return core.DBErr(err)
		}
		if !p.active {
			return core.Invalid(field+".productId", p.sku+" está inativo.")
		}
		quantity := dec(row.Get(child, "quantity"))
		if !p.allowFraction && !quantity.Equal(quantity.Truncate(0)) {
			return core.Invalid(field+".quantity", p.sku+" não é vendido fracionado.")
		}
		row.Set(child, "line", int64(i+1))
		if blank(row.Get(child, "description")) {
			row.Set(child, "description", p.name)
		} else {
			row.Set(child, "description", strings.TrimSpace(row.Get(child, "description").(string)))
		}
		if p.unitCode != nil {
			row.Set(child, "unitCode", *p.unitCode)
		} else {
			row.Set(child, "unitCode", nil)
		}
		price, ok := row.Get(child, "unitPrice").(decimal.Decimal)
		if !ok {
			price = p.currentPrice()
		}
		row.Set(child, "unitPrice", price.Round(2))
		gross := quantity.Mul(price).Round(2)
		percent := dec(row.Get(child, "discountPercent"))
		var discount decimal.Decimal
		if percent.IsPositive() {
			discount = percentOf(gross, percent)
		} else {
			row.Set(child, "discountPercent", decimal.New(0, -4))
			discount = dec(row.Get(child, "discountAmount")).Round(2)
		}
		row.Set(child, "discountAmount", discount)
		if discount.GreaterThan(gross) {
			return core.Invalid(field+".discountAmount", "O desconto não pode ser maior que o valor do item.")
		}
		total := gross.Sub(discount)
		row.Set(child, "total", total.Round(2))
		subtotal = subtotal.Add(gross)
		itemsDiscount = itemsDiscount.Add(discount)
		itemsTotal = itemsTotal.Add(total)
	}
	percent := dec(order.Get("discountPercent"))
	var general decimal.Decimal
	if percent.IsPositive() {
		general = percentOf(itemsTotal, percent)
	} else {
		order.Set("discountPercent", decimal.New(0, -4))
		general = dec(order.Get("generalDiscountAmount")).Round(2)
	}
	order.Set("generalDiscountAmount", general)
	if general.GreaterThan(itemsTotal) {
		return core.Invalid("generalDiscountAmount", "O desconto não pode ser maior que os itens.")
	}
	// The general discount by the totals of the items; the last one takes the cents
	count := len(order.Children[0])
	given := decimal.Zero
	for i := range order.Children[0] {
		row := &order.Children[0][i]
		var share decimal.Decimal
		switch {
		case i == count-1:
			share = general.Sub(given)
		case itemsTotal.IsZero():
			share = decimal.Zero
		default:
			share = general.Mul(dec(row.Get(child, "total"))).DivRound(itemsTotal, 2)
		}
		given = given.Add(share)
		row.Set(child, "apportionedDiscount", share.Round(2))
	}
	discount := itemsDiscount.Add(general)
	total := subtotal.Sub(discount).Add(dec(order.Get("freightAmount"))).Add(dec(order.Get("otherAmount")))
	order.Set("subtotal", subtotal.Round(2))
	order.Set("discountAmount", discount.Round(2))
	order.Set("total", total.Round(2))
	return nil
}

// approveDiscount: a discount above the limit needs sales.discount_override (04 §11.1); who
// grants it is recorded. The manager's approval token is still to come.
func approveDiscount(caller *core.Caller, order *core.Record) error {
	subtotal := dec(order.Get("subtotal"))
	percent := decimal.Zero
	if !subtotal.IsZero() {
		percent = dec(order.Get("discountAmount")).Shift(2).Div(subtotal).RoundBank(4)
	}
	if !percent.GreaterThan(MaxDiscountPercentWithoutApproval) {
		order.Set("approvedDiscountBy", nil)
		return nil
	}
	if !caller.Can("sales.discount_override") {
		return core.Forbidden("discount_requires_approval",
			fmt.Sprintf("Desconto acima de %s%% exige aprovação.", MaxDiscountPercentWithoutApproval.String()))
	}
	order.Set("approvedDiscountBy", caller.UserID)
	return nil
}

type orderHooks struct{ core.NoHooks }

func (orderHooks) Validate(tx *core.Tx, caller *core.Caller, record, existing *core.Record) error {
	viewAll := caller.Can(ViewAll)
	// The number is taken last, right before the stock and the money: its sequence stays
	// locked until the commit, so the other sales of the company wait for this one
	numbering := existing == nil && record.Get("number") == nil
	if existing != nil {
		if err := core.RequireEditable(existing, editable...); err != nil {
			return err
		}
		record.Set("status", existing.Get("status"))
		if !viewAll || record.Get("sellerId") == nil {
			record.Set("sellerId", existing.Get("sellerId"))
		}
	} else if numbering {
		if status(record) != "quote" {
			record.Set("status", "draft")
		}
		// Only who sees every sale sells in another's name
		if record.Get("sellerId") == nil || !viewAll {
			record.Set("sellerId", caller.UserID)
		}
		for _, name := range []string{"cashSessionId", "serviceOrderId", "approvedDiscountBy", "confirmedAt"} {
			record.Set(name, nil)
		}
	}
	for _, name := range []string{"completedAt", "cancelledAt", "cancelReason"} {
		record.Set(name, nil)
	}
	for _, name := range []string{"paidAmount", "changeAmount", "totalCost"} {
		record.Set(name, decimal.New(0, -2))
	}
	for i := range record.Children[0] {
		record.Children[0][i].Set(items(), "unitCost", decimal.New(0, -4))
	}
	store := *uuidOf(record.Get("storeId"))
	found, err := core.Exists(tx.Ctx(), tx, &registers.Store, store)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	if record.Get("warehouseId") == nil {
		var id uuid.UUID
		err := tx.Row("select id from warehouse where store_id = $1 and is_default order by id limit 1", store).Scan(&id)
		if core.IsNoRows(err) {
			return core.Invalid("warehouseId", "A loja não tem depósito padrão.")
		}
		if err != nil {
			return core.DBErr(err)
		}
		record.Set("warehouseId", id)
	}
	if err := stock.RequireWarehouse(tx, uuidOf(record.Get("warehouseId")), "warehouseId"); err != nil {
		return err
	}
	var ofStore uuid.UUID
	var allowSale bool
	if err := tx.Row("select store_id, allow_sale from warehouse where id = $1", record.Get("warehouseId")).
		Scan(&ofStore, &allowSale); err != nil {
		return core.DBErr(err)
	}
	if ofStore != store {
		return core.Invalid("warehouseId", "O depósito deve ser da loja da venda.")
	}
	if !allowSale {
		return core.Invalid("warehouseId", "O depósito não permite venda.")
	}
	if customer := uuidOf(record.Get("customerId")); customer != nil {
		var name string
		var document *string
		var isCustomer, active bool
		err := tx.Row("select name, document, is_customer, active from partner where id = $1", *customer).
			Scan(&name, &document, &isCustomer, &active)
		if err != nil && !core.IsNoRows(err) {
			return core.DBErr(err)
		}
		if err != nil || !isCustomer || !active {
			return core.Invalid("customerId", "O parceiro não é um cliente ativo.")
		}
		if blank(record.Get("customerName")) {
			record.Set("customerName", name)
		}
		if record.Get("customerDocument") == nil && document != nil {
			record.Set("customerDocument", *document)
		}
	}
	if term := uuidOf(record.Get("paymentTermId")); term != nil {
		found, err := core.Exists(tx.Ctx(), tx, &registers.PaymentTerm, *term)
		if err != nil {
			return err
		}
		if !found {
			return core.Invalid("paymentTermId", "Condição de pagamento não encontrada.")
		}
	}
	if issue, ok := record.Get("issueDate").(core.Date); ok && status(record) == "quote" && record.Get("validUntil") == nil {
		record.Set("validUntil", core.Date{Time: issue.AddDate(0, 0, QuoteValidityDays)})
	}
	if err := Compute(tx, record); err != nil {
		return err
	}
	if err := approveDiscount(caller, record); err != nil {
		return err
	}
	// A confirmed sale moves its reservation to the new items
	if existing != nil && status(existing) == "confirmed" {
		if err := Release(tx, existing); err != nil {
			return err
		}
		if err := Reserve(tx, record); err != nil {
			return err
		}
	}
	if numbering {
		if _, err := core.Number(tx, record, "sales_order"); err != nil {
			return err
		}
	}
	// POST with "complete": true (POS, mobile)
	if completing, _ := record.Body["complete"].(bool); existing == nil && completing && status(record) != "completed" {
		if err := caller.Require("sales.complete"); err != nil {
			return err
		}
		if record.ID == nil {
			id := core.NewID()
			record.ID = &id
		}
		return Complete(tx, record, false)
	}
	return nil
}

func (orderHooks) BeforeDelete(tx *core.Tx, record *core.Record) error {
	if err := core.RequireEditable(record, editable...); err != nil {
		return err
	}
	if status(record) == "confirmed" {
		return Release(tx, record)
	}
	return nil
}

// Present: costs need products.view_cost
func (orderHooks) Present(_ *core.App, caller *core.Caller, _ *core.Record, view *core.Object) error {
	if !caller.Can(ViewCost) {
		hideCost(view)
	}
	return nil
}

func (orderHooks) Owner(_ *core.App, caller *core.Caller) []string {
	if caller.Can(ViewAll) {
		return nil
	}
	return []string{"sellerId"}
}

func (orderHooks) Filter(origin core.Origin, q *core.Query) error {
	from, err := origin.DateParam("dateFrom")
	if err != nil {
		return err
	}
	if from != nil {
		q.Push(" and issue_date >= ").Bind(*from)
	}
	to, err := origin.DateParam("dateTo")
	if err != nil {
		return err
	}
	if to != nil {
		q.Push(" and issue_date <= ").Bind(*to)
	}
	return nil
}

func hideCost(view *core.Object) {
	view.Set("totalCost", nil)
	list, _ := view.Get("items")
	rows, _ := list.([]any)
	for _, each := range rows {
		if item, ok := each.(*core.Object); ok {
			item.Set("unitCost", nil)
		}
	}
}

type handlers struct{ app *core.App }

// quote is draft -> quote
func quote(_ context.Context, a *core.Action) error {
	if s := a.Status(); s != "draft" {
		return core.InvalidStatus(s, "orçar")
	}
	a.Record.Set("status", "quote")
	if a.Record.Get("validUntil") == nil {
		a.Record.Set("validUntil", core.Date{Time: core.Today().AddDate(0, 0, QuoteValidityDays)})
	}
	return nil
}

// confirm is draft or quote -> confirmed, reserving the stock
func confirm(_ context.Context, a *core.Action) error {
	if s := a.Status(); s != "draft" && s != "quote" {
		return core.InvalidStatus(s, "confirmar")
	}
	if err := quoteExpired(a.Record); err != nil {
		return err
	}
	if err := Reserve(a.Tx, a.Record); err != nil {
		return err
	}
	a.Record.Set("status", "confirmed")
	a.Record.Set("confirmedAt", a.Tx.Now)
	return nil
}

// ReplacingRows are the rows of a list that replaces the child's (new ids): 422 when null
func ReplacingRows(child *core.Child, value any, present bool) ([]core.ChildRecord, error) {
	if !present || value == nil {
		return nil, core.Invalid(child.Name, "não deve ser nulo")
	}
	rows, err := child.ReadRows(value)
	if err != nil {
		return nil, err
	}
	var errs core.Errors
	child.Check(rows, &errs)
	if err := errs.Check(); err != nil {
		return nil, err
	}
	for i := range rows {
		rows[i].ID = nil
	}
	return rows, nil
}

type completeInput struct {
	core.ID
	core.RecordBody
}

// completeOrder: the payments given replace the sale's; without them, the sale's are used
func (h handlers) completeOrder(ctx context.Context, in *completeInput) (*core.Raw, error) {
	body, err := in.Value()
	if err != nil {
		return nil, err
	}
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	current := a.Status()
	if !slices.Contains(editable, current) {
		return nil, core.InvalidStatus(current, "concluir")
	}
	if body.Present {
		given, _ := body.Value.(map[string]any)
		if payments, present := given["payments"]; present {
			rows, err := ReplacingRows(PaymentsChild(), payments, present)
			if err != nil {
				return nil, err
			}
			a.Record.Children[1] = rows
		}
	}
	if err := Complete(a.Tx, a.Record, current == "confirmed"); err != nil {
		return nil, err
	}
	return a.Done(ctx, h.app)
}

// cancel is -> cancelled, undoing the reservation or the completion
func (h handlers) cancel(ctx context.Context, in *core.CancelInput) (*core.Raw, error) {
	reason, err := in.Reason()
	if err != nil {
		return nil, err
	}
	a, err := core.Act(ctx, h.app, &Order, in.ID.ID)
	if err != nil {
		return nil, err
	}
	defer a.Tx.Close()
	switch s := a.Status(); s {
	case "draft", "quote", "expired":
	case "confirmed":
		if err := Release(a.Tx, a.Record); err != nil {
			return nil, err
		}
	case "completed":
		if err := cancelCompleted(a.Tx, a.Record); err != nil {
			return nil, err
		}
	default:
		return nil, core.InvalidStatus(s, "cancelar")
	}
	a.Record.Set("status", "cancelled")
	a.Record.Set("cancelledAt", a.Tx.Now)
	a.Record.Set("cancelReason", reason)
	return a.Done(ctx, h.app)
}

// duplicate is a new draft with the items at the current prices
func (h handlers) duplicate(ctx context.Context, in *core.ID) (*core.CreatedJSON, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	original, err := core.Find(ctx, tx, &Order, in.ID, false)
	if err != nil {
		return nil, err
	}
	if original == nil {
		return nil, core.NotFound()
	}
	if err := core.RequireVisible(h.app, caller, original); err != nil {
		return nil, err
	}
	order := core.EmptyRecord(&Order)
	newID := core.NewID()
	order.ID = &newID
	for _, name := range []string{"channel", "customerId", "customerName", "customerDocument", "storeId", "warehouseId",
		"paymentTermId", "discountPercent", "generalDiscountAmount", "freightAmount", "otherAmount", "shippingAddress",
		"notes", "internalNotes"} {
		order.Set(name, original.Get(name))
	}
	if dec(original.Get("discountPercent")).IsPositive() {
		order.Set("generalDiscountAmount", nil)
	}
	child := items()
	for _, each := range original.Children[0] {
		row := child.Row()
		rowID := core.NewID()
		row.ID = &rowID
		for _, name := range []string{"productId", "quantity", "discountPercent", "discountAmount", "commissionPercent", "notes"} {
			row.Set(child, name, each.Get(child, name))
		}
		if dec(each.Get(child, "discountPercent")).IsPositive() {
			row.Set(child, "discountAmount", nil)
		}
		order.Children[0] = append(order.Children[0], row)
	}
	if err := Order.Hooks.Validate(tx, caller, order, nil); err != nil {
		return nil, err
	}
	if err := core.Insert(tx, order); err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, newID)
	if err != nil {
		return nil, err
	}
	return core.NewCreatedJSON(view, core.OriginFrom(ctx).Base()+"/v1/sales-orders/"+newID.String()), nil
}

// calculate is the cart of the POS: the totals of the sale, nothing saved
func (h handlers) calculate(ctx context.Context, in *core.RecordBody) (*core.Raw, error) {
	order, err := in.Record(&Order)
	if err != nil {
		return nil, err
	}
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	err = Compute(tx, order)
	tx.Close()
	if err != nil {
		return nil, err
	}
	view := order.View()
	if !caller.Can(ViewCost) {
		hideCost(view)
	}
	return core.Reply(view), nil
}

// PrintedPayment is a payment of a printed sale
type PrintedPayment struct {
	Method         *string `json:"method" doc:"O nome da forma de pagamento"`
	Amount         *string `json:"amount"`
	Installments   *int64  `json:"installments"`
	ReceivedAmount *string `json:"receivedAmount" doc:"Em dinheiro: o recebido, para o troco"`
}

// Printed is the data of a printed sale
type Printed struct {
	Company      *Party           `json:"company"`
	Store        *Party           `json:"store"`
	Customer     Party            `json:"customer"`
	Order        *core.Object     `json:"order"`
	Payments     []PrintedPayment `json:"payments"`
	TotalInWords string           `json:"totalInWords"`
}

// printOrder is the data of the printed sale
func (h handlers) printOrder(ctx context.Context, in *core.ID) (*core.Raw, error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var order *core.Record
	printed := Printed{Payments: []PrintedPayment{}}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if order, err = core.Find(ctx, q, &Order, in.ID, false); err != nil {
			return err
		}
		if order == nil {
			return core.NotFound()
		}
		if err := core.RequireVisible(h.app, caller, order); err != nil {
			return err
		}
		if printed.Company, err = CompanyParty(ctx, q, tenant); err != nil {
			return err
		}
		if printed.Store, err = StoreParty(ctx, q, uuidOf(order.Get("storeId"))); err != nil {
			return err
		}
		email, phone, err := Contact(ctx, q, uuidOf(order.Get("customerId")))
		if err != nil {
			return err
		}
		name, _ := order.Text("customerName")
		document, _ := order.Text("customerDocument")
		printed.Customer = Customer(name, document, email, phone)
		child := PaymentsChild()
		for _, row := range order.Children[1] {
			var method *string
			err := q.QueryRow(ctx, "select name from payment_method where id = $1", row.Get(child, "paymentMethodId")).Scan(&method)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
			money := func(name string) *string {
				if d, ok := row.Get(child, name).(decimal.Decimal); ok {
					text := core.Scaled(d, 2)
					return &text
				}
				return nil
			}
			payment := PrintedPayment{Method: method, Amount: money("amount"), ReceivedAmount: money("receivedAmount")}
			if n, ok := row.Get(child, "installments").(int64); ok {
				payment.Installments = &n
			}
			printed.Payments = append(printed.Payments, payment)
		}
		return nil
	})
	if err != nil {
		return nil, err
	}
	if printed.Order, err = core.Present(h.app, caller, order); err != nil {
		return nil, err
	}
	printed.TotalInWords = InWords(dec(order.Get("total")))
	return core.Reply(printed), nil
}

// ExpiryLock is the advisory lock of the expiry of the quotes
const ExpiryLock = 1101

// ExpireQuotes makes the quotes past their validity expired (04 §11.3), every hour, in the
// schema of every company. A direct update: it makes no revision, as a job of the system.
func ExpireQuotes(ctx context.Context, db *core.DB) (int64, error) {
	conn, err := db.Acquire(ctx)
	if err != nil {
		return 0, err
	}
	defer conn.Release()
	tx, err := conn.Begin(ctx)
	if err != nil {
		return 0, core.DBErr(err)
	}
	defer tx.Rollback(context.WithoutCancel(ctx))
	var locked bool
	if err := tx.QueryRow(ctx, "select pg_try_advisory_xact_lock($1)", ExpiryLock).Scan(&locked); err != nil || !locked {
		return 0, core.DBErr(err)
	}
	rows, err := tx.Query(ctx, "select id from public.company order by id")
	if err != nil {
		return 0, core.DBErr(err)
	}
	var companies []string
	for rows.Next() {
		var id string
		if err := rows.Scan(&id); err != nil {
			rows.Close()
			return 0, core.DBErr(err)
		}
		companies = append(companies, id)
	}
	rows.Close()
	var expired int64
	for _, company := range companies {
		// The rows of the company (row level security), until the next one
		if _, err := tx.Exec(ctx, "select set_config('app.tenant_id', $1, true)", company); err != nil {
			return expired, core.DBErr(err)
		}
		// As the day ends in São Paulo
		tag, err := tx.Exec(ctx, `update sales_order set status = 'expired', updated_at = now()
			where status = 'quote' and valid_until < (now() at time zone 'America/Sao_Paulo')::date`)
		if err != nil {
			return expired, core.DBErr(err)
		}
		expired += tag.RowsAffected()
	}
	return expired, core.DBErr(tx.Commit(ctx))
}

func Routes(app *core.App, api huma.API) {
	h := handlers{app: app}
	const base = "/v1/sales-orders"
	order := core.Ref(api, &Order)
	core.Routes(app, api, base, &Order)
	huma.Register(api, core.Op(http.MethodPost, base+"/calculate", "calculate-sales-orders", "SalesOrders",
		"O carrinho do PDV: os totais da venda, sem salvar", core.Auth("sales.create"), core.Accepts(order, true),
		core.Responds(http.StatusOK, order)), h.calculate)
	core.DocumentAction(api, app, &Order, base, "quote", "Orça: rascunho -> orçamento", "sales.update", quote)
	core.DocumentAction(api, app, &Order, base, "confirm", "Confirma, reservando o estoque", "sales.update", confirm)
	payments := &huma.Schema{Type: "object", Properties: map[string]*huma.Schema{
		"payments": {Type: "array", Items: &huma.Schema{Ref: "#/components/schemas/SalesOrderPayment"},
			Description: "Substituem os pagamentos da venda; sem eles, valem os da venda"},
	}}
	payments.PrecomputeMessages()
	core.RegisterOptional(api, core.ActionOp(api, &Order, http.MethodPost, base, "complete",
		"Conclui: baixa o estoque, gera o financeiro e o caixa", "sales.complete", core.Accepts(payments, false)),
		h.completeOrder)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "cancel",
		"Cancela, desfazendo a reserva ou a conclusão", "sales.cancel"), h.cancel)
	huma.Register(api, core.ActionOp(api, &Order, http.MethodPost, base, "duplicate",
		"Um rascunho novo com os itens aos preços de hoje", "sales.create",
		core.Responds(http.StatusCreated, order), func(op *huma.Operation) {
			delete(op.Responses, "200")
			op.DefaultStatus = http.StatusCreated
		}), h.duplicate)
	huma.Register(api, core.Op(http.MethodGet, base+"/{id}/print", "print-sales-orders", "SalesOrders",
		"Os dados da venda impressa", core.Auth("sales.read"), core.Answers(http.StatusNotFound),
		core.Responds(http.StatusOK, PrintSchema(api, "order", order, map[string]*huma.Schema{
			"payments":     core.ListOf(core.SchemaOf(api, PrintedPayment{})),
			"totalInWords": {Type: "string", Description: "O total por extenso"},
		}))), h.printOrder)
	cashRoutes(app, api)
}
