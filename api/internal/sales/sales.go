// Package sales is the sales (04 §8, §11.1, §11.3): draft, quote, confirmed (stock
// reserved), completed (stock out, money in) or cancelled/expired. Items and payments change
// while draft, quote or confirmed (the reservation follows); POST with "complete": true
// creates and completes it at once (POS, mobile). Without sales.view_all a seller only sees
// their own sales. Cash sessions and the printed sale are here too.
//
// The status of a sale moves only by its actions (POST /v1/sales-orders/{id}/<action>):
//
//	action    from                              to         what else happens
//	quote     draft                             quote      validUntil set (settings.quoteValidityDays)
//	confirm   draft, quote                      confirmed  the stock is reserved (stock.Reserve)
//	complete  draft, quote, confirmed           completed  the stock goes out and the payments
//	                                                       are taken (Complete)
//	cancel    draft, quote, expired, confirmed  cancelled  a reservation is released; a
//	          completed (CancelWindowDays)                 completed sale has its stock and
//	                                                       money undone (cancelCompleted)
//
// A quote whose validUntil passed becomes expired by a job that runs every hour (ExpireQuotes).
//
// Only draft, quote and confirmed are editable (PUT, DELETE): a completed or cancelled sale
// is history. The files: sales.go (the record, its totals and its actions), charges.go
// (the payments: cash, titles, card fees), cash.go (the cash sessions), print.go (the printed
// sale).
package sales

import (
	"context"
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/contracts"
	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
	"decisao/internal/stock"
)

const (
	ViewAll  = "sales.view_all"
	ViewCost = "products.view_cost"
	// Who sells without connection (the desktop, the mobile): sends offlineAt
	Offline          = "sales.offline"
	CancelWindowDays = 7
)

var (
	editable      = []string{"draft", "quote", "confirmed"}
	moneyRules    = []core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	optionalMoney = []core.Rule{core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	percentRules  = []core.Rule{core.DecimalMin("0", true), core.DecimalMax("100", true), core.DigitsRule(3, 4)}
)

var Order = core.Spec{
	Entity:     "SalesOrder",
	Table:      "sales_order",
	Permission: "sales",
	StoreField: "storeId",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// PV-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("channel", "channel", core.Text).With(core.NotNull, core.Pattern("counter|pos|mobile|phone|online|field|desktop")).Or("counter"),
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
		core.Dec("totalCost", "total_cost", 2).In(core.ReadOnly).Value("0.00").Guard("products.view_cost"),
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
		// When it was made at a counter without connection (the desktop, 12 §4.2): taken on
		// create only, it gives the issueDate, and the stock may go below zero
		core.F("offlineAt", "offline_at", core.InstantKind),
		// A sale made offline that took more stock than there was: to be checked
		core.F("stockReview", "stock_review", core.Bool).In(core.ReadOnly).Value(false),
		// A sale made offline that joined its cash session after the closing (13 §3.3)
		core.F("lateEntry", "late_entry", core.Bool).In(core.ReadOnly).Value(false),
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
				// Of a product tracked by lot or serial: [{code, quantity}] that leave, adding to
				// the quantity; required to complete
				core.F("lots", "lots", core.JSONKind).ListOf("LotInput").OrEmpty(),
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
	// The desktop sends the sales it made offline again until it gets an answer
	ClientIDs: true,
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
		line := stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity)
		line.Lots = stock.ItemLots(child, &row)
		lines = append(lines, line)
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
		CategoryCode: finance.SalesCategory, OfflineAt: instantOf(order.Get("offlineAt"))}
}

func instantOf(v any) *time.Time {
	if t, ok := v.(time.Time); ok {
		return &t
	}
	return nil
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
	offline := order.Get("offlineAt") != nil
	// A sale made offline goes through without the lots it did not give (13 §3)
	source := stock.SourceOf("sale", "sales_order", order.Id())
	source.LotsOptional = offline
	moved, err := stock.MoveLines(tx, warehouse(order), stock.Out, source, Lines(order), offline)
	if err != nil {
		return err
	}
	if offline {
		short, err := belowZero(tx, warehouse(order), Lines(order))
		if err != nil {
			return err
		}
		order.Set("stockReview", short)
	}
	child := items()
	// The cost of what did not move the stock (a service, a product without stock control): the
	// average cost of the product, all of them in one query
	var unmoved []uuid.UUID
	for i, m := range moved {
		if id := uuidOf(order.Children[0][i].Get(child, "productId")); m == nil && id != nil {
			unmoved = append(unmoved, *id)
		}
	}
	average := map[uuid.UUID]decimal.Decimal{}
	if len(unmoved) > 0 {
		rows, err := tx.Query(tx.Ctx(), "select id, average_cost from product where tenant_id = $1 and id = any($2)", tx.Tenant, unmoved)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var id uuid.UUID
			var cost decimal.Decimal
			if err := rows.Scan(&id, &cost); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			average[id] = cost
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
	}
	totalCost := decimal.Zero
	for i, m := range moved {
		row := &order.Children[0][i]
		var unitCost decimal.Decimal
		if m != nil {
			unitCost = m.UnitCost
		} else if id := uuidOf(row.Get(child, "productId")); id != nil {
			unitCost = average[*id]
		}
		totalCost = totalCost.Add(dec(row.Get(child, "quantity")).Mul(unitCost))
		row.Set(child, "unitCost", unitCost.Round(4))
	}
	order.Set("totalCost", totalCost.Round(2))
	if err := Collect(tx, charge, payments, checked); err != nil {
		return err
	}
	order.Set("lateEntry", checked.Session != nil && checked.Session.Closed)
	if checked.Session != nil && checked.Session.Closed {
		if err := Late(tx, checked.Session.ID); err != nil {
			return err
		}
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
	child := items()
	back := Lines(order)
	for i := range back {
		if cost, ok := order.Children[0][i].Get(child, "unitCost").(decimal.Decimal); ok {
			back[i].UnitCost = &cost
		}
	}
	// Return stock first so lock acquisition follows Complete's stock_balance -> financial_* order.
	source := stock.SourceOf("sale_return", "sales_order", order.Id())
	source.LotsOptional = true
	if _, err := stock.MoveLines(tx, warehouse(order), stock.In, source, back, false); err != nil {
		return err
	}
	return Undo(tx, "sales_order", order.Id(), "Cancelamento da venda "+code)
}

// belowZero: the sale left a product of the warehouse with less available than nothing
func belowZero(tx *core.Tx, warehouse uuid.UUID, lines []stock.Line) (bool, error) {
	products := make([]uuid.UUID, len(lines))
	for i, l := range lines {
		products[i] = l.Product
	}
	var short bool
	err := tx.Row("select exists (select 1 from stock_balance where tenant_id = $1 and warehouse_id = $2 and product_id = any($3) and quantity - reserved_quantity < 0)",
		tx.Tenant, warehouse, products).Scan(&short)
	return short, core.DBErr(err)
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
	// The lowest price since an offline sale (sale or promotional), from the history
	lowest decimal.NullDecimal
}

// lowestSince fills the lowest price each product had from at (the moment of an offline
// sale) to now: the version in force at that moment and every later one, read from the
// history (audit_record of Product). A product with no history keeps its current price.
func lowestSince(ctx context.Context, q core.Querier, at time.Time, byID map[uuid.UUID]soldProduct) error {
	ids := make([]uuid.UUID, 0, len(byID))
	for id := range byID {
		ids = append(ids, id)
	}
	rows, err := q.Query(ctx, `select r.entity_id, min(least((r.data->>'salePrice')::numeric,
			coalesce((r.data->>'promoPrice')::numeric, (r.data->>'salePrice')::numeric)))
		from audit_record r join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id
		where r.tenant_id = $1 and r.entity_type = 'Product' and r.entity_id = any($2) and r.rev_type <> 2
		  and (v.timestamp >= $3 or r.revision_id = (select max(r2.revision_id) from audit_record r2
		      join audit_revision v2 on v2.tenant_id = r2.tenant_id and v2.id = r2.revision_id
		      where r2.tenant_id = $1 and r2.entity_type = 'Product' and r2.entity_id = r.entity_id and v2.timestamp < $3))
		group by r.entity_id`, q.TenantID(), ids, at.UnixMilli())
	if err != nil {
		return core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var id uuid.UUID
		var lowest decimal.NullDecimal
		if err := rows.Scan(&id, &lowest); err != nil {
			return core.DBErr(err)
		}
		p := byID[id]
		p.lowest = lowest
		byID[id] = p
	}
	return core.DBErr(rows.Err())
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
func Compute(ctx context.Context, q core.Querier, order *core.Record) error {
	var markdown decimal.Decimal
	return compute(ctx, q, order, nil, &markdown)
}

// compute is Compute, also giving the markdown: how much the items' prices are below the
// reference price, Σ round2(quantity × (reference − unit price)). The reference is the
// current price (promotional while it runs); on an edit, the lower of it and the price the
// item already had in the sale (a price raised after the sale was made asks no approval);
// on a sale made offline, the lowest price the product had since the sale (the device sold
// at the price it knew). A price typed below the reference is a discount (API-14).
func compute(ctx context.Context, q core.Querier, order *core.Record, previous map[uuid.UUID]decimal.Decimal, markdown *decimal.Decimal) error {
	*markdown = decimal.Zero
	child := items()
	ids := make([]uuid.UUID, 0, len(order.Children[0]))
	for i := range order.Children[0] {
		if id := uuidOf(order.Children[0][i].Get(child, "productId")); id != nil {
			ids = append(ids, *id)
		}
	}
	byID := make(map[uuid.UUID]soldProduct, len(ids))
	if len(ids) > 0 {
		rows, err := q.Query(ctx, `select p.id, p.sku, p.name, p.active, p.allow_fraction, u.code, p.sale_price, p.promo_price,
			p.promo_starts_at, p.promo_ends_at from product p left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
			where p.tenant_id = $1 and p.id = any($2)`, q.TenantID(), ids)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var pid uuid.UUID
			var p soldProduct
			if err := rows.Scan(&pid, &p.sku, &p.name, &p.active, &p.allowFraction, &p.unitCode, &p.salePrice, &p.promoPrice, &p.promoStarts, &p.promoEnds); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			byID[pid] = p
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
		if at, ok := order.Get("offlineAt").(time.Time); ok {
			if err := lowestSince(ctx, q, at, byID); err != nil {
				return err
			}
		}
	}
	subtotal, itemsDiscount, itemsTotal := decimal.Zero, decimal.Zero, decimal.Zero
	for i := range order.Children[0] {
		field := fmt.Sprintf("items[%d]", i)
		row := &order.Children[0][i]
		id := uuidOf(row.Get(child, "productId"))
		if id == nil {
			return core.Invalid(field+".productId", "Produto não encontrado.")
		}
		p, ok := byID[*id]
		if !ok {
			return core.Invalid(field+".productId", "Produto não encontrado.")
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
		price = price.Round(2)
		row.Set(child, "unitPrice", price)
		gross := quantity.Mul(price).Round(2)
		reference := p.currentPrice()
		if p.lowest.Valid && p.lowest.Decimal.LessThan(reference) {
			reference = p.lowest.Decimal
		}
		if before, ok := previous[*id]; ok && before.LessThan(reference) {
			reference = before
		}
		if price.LessThan(reference) {
			*markdown = markdown.Add(quantity.Mul(reference.Sub(price)).Round(2))
		}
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
// grants it is recorded. The discount counts the markdown (prices typed below the
// reference, see compute) over the subtotal at the reference prices, so lowering the unit
// price is no way around the limit (API-14). Without the permission, the approvalToken of the
// body (a manager's, from POST /v1/auth/verify-approval, for this seller) approves it.
func approveDiscount(jwt *core.JWT, caller *core.Caller, order *core.Record, markdown, limit decimal.Decimal) error {
	base := dec(order.Get("subtotal")).Add(markdown)
	percent := decimal.Zero
	if !base.IsZero() {
		percent = dec(order.Get("discountAmount")).Add(markdown).Shift(2).Div(base).RoundBank(4)
	}
	if !percent.GreaterThan(limit) {
		order.Set("approvedDiscountBy", nil)
		return nil
	}
	if caller.Can("sales.discount_override") {
		order.Set("approvedDiscountBy", caller.UserID)
		return nil
	}
	// The approval of a manager (POST /v1/auth/verify-approval), given to this seller here
	if text, ok := order.Body["approvalToken"].(string); ok && text != "" && jwt != nil {
		claims, code := jwt.ValidateApproval(text)
		if claims == nil {
			return core.Forbidden("approval_"+strings.TrimPrefix(code, "token_"), "A aprovação do gerente expirou ou é inválida. Peça de novo.")
		}
		if claims.Tenant == caller.CompanyID && claims.Seller == caller.UserID {
			order.Set("approvedDiscountBy", claims.Manager)
			return nil
		}
	}
	return core.Forbidden("discount_requires_approval",
		fmt.Sprintf("Desconto acima de %s%% exige aprovação.", limit.String()))
}

// previousPrices is the lowest unit price of each product in the sale before the edit
func previousPrices(existing *core.Record) map[uuid.UUID]decimal.Decimal {
	if existing == nil {
		return nil
	}
	child := items()
	prices := map[uuid.UUID]decimal.Decimal{}
	for i := range existing.Children[0] {
		row := &existing.Children[0][i]
		id := uuidOf(row.Get(child, "productId"))
		price, ok := row.Get(child, "unitPrice").(decimal.Decimal)
		if id == nil || !ok {
			continue
		}
		if before, seen := prices[*id]; !seen || price.LessThan(before) {
			prices[*id] = price
		}
	}
	return prices
}

type orderHooks struct{ core.NoHooks }

// Validate runs on every create and edit of a sale, in its transaction. The body never sets
// what the API decides: the status (only the actions move it, see the package), the seller
// (the caller, unless they have sales.view_all), the stamps of the actions, the paid and
// cost amounts. It fills the defaults (the default warehouse of the store, the customer's
// name and document, the validity of a quote), checks the references, computes the totals
// and checks the discount. On a confirmed sale the reservation follows the new items.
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
		record.Set("offlineAt", existing.Get("offlineAt"))
		if !viewAll || record.Get("sellerId") == nil {
			record.Set("sellerId", existing.Get("sellerId"))
		}
	} else if numbering {
		if at, ok := record.Get("offlineAt").(time.Time); ok {
			// Sold without connection: who may (13 §1)
			if err := caller.Require(Offline); err != nil {
				return err
			}
			// A clock ahead of the server's is taken as now
			if at.After(tx.Now) {
				at = tx.Now
				record.Set("offlineAt", at)
			}
			record.Set("issueDate", core.Date{Time: core.LocalDate(at)})
		}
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
	if existing != nil {
		record.Set("stockReview", existing.Get("stockReview"))
	} else {
		record.Set("stockReview", false)
	}
	for _, name := range []string{"paidAmount", "changeAmount", "totalCost"} {
		record.Set(name, decimal.New(0, -2))
	}
	for i := range record.Children[0] {
		record.Children[0][i].Set(items(), "unitCost", decimal.New(0, -4))
	}
	if err := stock.ResolveStoreWarehouse(tx, record, true, "O depósito deve ser da loja da venda."); err != nil {
		return err
	}
	if err := stock.CheckItemLots(tx, record, 0, false, nil); err != nil {
		return err
	}
	if customer := uuidOf(record.Get("customerId")); customer != nil {
		var name string
		var document *string
		var isCustomer, active bool
		err := tx.Row("select name, document, is_customer, active from partner where tenant_id = $1 and id = $2", tx.Tenant, *customer).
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
	settings, err := core.LoadCompanySettings(tx.Ctx(), tx, tx.Tenant)
	if err != nil {
		return err
	}
	if issue, ok := record.Get("issueDate").(core.Date); ok && status(record) == "quote" && record.Get("validUntil") == nil {
		record.Set("validUntil", core.Date{Time: issue.AddDate(0, 0, settings.QuoteValidityDays)})
	}
	var markdown decimal.Decimal
	if err := compute(tx.Ctx(), tx, record, previousPrices(existing), &markdown); err != nil {
		return err
	}
	if err := approveDiscount(tx.App.JWT, caller, record, markdown, settings.MaxDiscountPercentWithoutApproval); err != nil {
		return err
	}
	// A confirmed sale moves its reservation to the new items
	if existing != nil && status(existing) == "confirmed" {
		if err := stock.RebalanceReservation(tx, warehouse(existing), Lines(existing), warehouse(record), Lines(record)); err != nil {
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
func (orderHooks) Present(_ context.Context, _ *core.App, caller *core.Caller, _ *core.Record, view *core.Object) error {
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

// begin is an action on a sale the caller can see
func (h handlers) begin(c fiber.Ctx, permission string) (*core.Action, error) {
	a, err := core.BeginAction(h.app, c, &Order, permission)
	if err != nil {
		return nil, err
	}
	if err := core.RequireVisible(h.app, a.Caller, a.Existing); err != nil {
		a.Tx.Close()
		return nil, err
	}
	return a, nil
}

// quote is draft -> quote
func (h handlers) quote(c fiber.Ctx) error {
	a, err := h.begin(c, "sales.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if s := a.Status(); s != "draft" {
		return core.InvalidStatus(s, "orçar")
	}
	a.Record.Set("status", "quote")
	if a.Record.Get("validUntil") == nil {
		settings, err := core.LoadCompanySettings(a.Tx.Ctx(), a.Tx, a.Tx.Tenant)
		if err != nil {
			return err
		}
		a.Record.Set("validUntil", core.Date{Time: core.Today().AddDate(0, 0, settings.QuoteValidityDays)})
	}
	return a.Finish(h.app, c)
}

// confirm is draft or quote -> confirmed, reserving the stock
func (h handlers) confirm(c fiber.Ctx) error {
	a, err := h.begin(c, "sales.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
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
	return a.Finish(h.app, c)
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

// completeOrder: the payments given replace the sale's; without them, the sale's are used
func (h handlers) completeOrder(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	a, err := h.begin(c, "sales.complete")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	current := a.Status()
	if !slices.Contains(editable, current) {
		return core.InvalidStatus(current, "concluir")
	}
	if body.Present {
		// Not an object: as a body without payments
		given, _ := body.Value.(map[string]any)
		payments, present := given["payments"]
		rows, err := ReplacingRows(PaymentsChild(), payments, present)
		if err != nil {
			return err
		}
		a.Record.Children[1] = rows
	}
	if err := Complete(a.Tx, a.Record, current == "confirmed"); err != nil {
		return err
	}
	return a.Finish(h.app, c)
}

// ReadReason is the reason of a cancel body: NotBlank, at most 1000
func ReadReason(c fiber.Ctx) (string, error) {
	return core.ReadReason(c, "cancel", 1000)
}

// cancel is -> cancelled, undoing the reservation or the completion
func (h handlers) cancel(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	reason, err := ReadReason(c)
	if err != nil {
		return err
	}
	a, err := h.begin(c, "sales.cancel")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	switch s := a.Status(); s {
	case "draft", "quote", "expired":
	case "confirmed":
		if err := Release(a.Tx, a.Record); err != nil {
			return err
		}
	case "completed":
		if err := cancelCompleted(a.Tx, a.Record); err != nil {
			return err
		}
	default:
		return core.InvalidStatus(s, "cancelar")
	}
	a.Record.Set("status", "cancelled")
	a.Record.Set("cancelledAt", a.Tx.Now)
	a.Record.Set("cancelReason", reason)
	return a.Finish(h.app, c)
}

// review marks as checked a sale made offline that took more stock than there was (docs/12
// §4.2): the stock was looked at and adjusted where needed. Again on one already checked, it
// answers the sale as it is.
func (h handlers) review(c fiber.Ctx) error {
	a, err := h.begin(c, "sales.update")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	a.Record.Set("stockReview", false)
	return a.Finish(h.app, c)
}

// duplicate is a new draft with the items at the current prices
func (h handlers) duplicate(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "sales.create", "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	original, err := core.Find(ctx, tx, &Order, id, false)
	if err != nil {
		return err
	}
	if original == nil {
		return core.NotFound()
	}
	if err := core.RequireVisible(h.app, caller, original); err != nil {
		return err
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
		return err
	}
	if err := core.Insert(tx, order); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	view, err := core.Answer(ctx, h.app, caller, &Order, newID)
	if err != nil {
		return err
	}
	return core.Created(c, view, core.OriginOf(c).Base()+"/v1/sales-orders/"+newID.String())
}

// calculate is the cart of the POS: the totals of the sale, nothing saved
func (h handlers) calculate(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	order, err := core.ReadRecord(&Order, body)
	if err != nil {
		return err
	}
	tenant, err := caller.Allow("sales.create")
	if err != nil {
		return err
	}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		return Compute(ctx, q, order)
	})
	if err != nil {
		return err
	}
	view := order.View()
	if !caller.Can(ViewCost) {
		hideCost(view)
	}
	return core.OK(c, view)
}

// printOrder is the data of the printed sale
func (h handlers) printOrder(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "sales.read", "id")
	if err != nil {
		return err
	}
	var order *core.Record
	var company, store, customer, contract, nfce any
	payments := []any{}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		var err error
		if order, err = core.Find(ctx, q, &Order, id, false); err != nil {
			return err
		}
		if order == nil {
			return core.NotFound()
		}
		if err := core.RequireVisible(h.app, caller, order); err != nil {
			return err
		}
		if company, err = CompanyParty(ctx, q, tenant); err != nil {
			return err
		}
		if store, err = StoreParty(ctx, q, uuidOf(order.Get("storeId"))); err != nil {
			return err
		}
		email, phone, err := Contact(ctx, q, uuidOf(order.Get("customerId")))
		if err != nil {
			return err
		}
		name, _ := order.Text("customerName")
		document, _ := order.Text("customerDocument")
		customer = Customer(name, document, email, phone)
		child := PaymentsChild()
		var paid []payment
		for _, row := range order.Children[1] {
			var method *string
			err := q.QueryRow(ctx, "select name from payment_method where tenant_id = $1 and id = $2", q.TenantID(), row.Get(child, "paymentMethodId")).Scan(&method)
			if err != nil && !core.IsNoRows(err) {
				return core.DBErr(err)
			}
			money := func(name string) any {
				if d, ok := row.Get(child, name).(decimal.Decimal); ok {
					return core.Scaled(d, 2)
				}
				return nil
			}
			payments = append(payments, core.Obj("method", method, "amount", money("amount"),
				"installments", row.Get(child, "installments"), "receivedAmount", money("receivedAmount")))
			paid = append(paid, payment{method: orNil(method), installments: row.Get(child, "installments"), amount: dec(row.Get(child, "amount"))})
		}
		if nfce, err = authorizedNFCe(ctx, q, id); err != nil {
			return err
		}
		values, err := contractValues(ctx, q, order, paid)
		if err != nil {
			return err
		}
		contract, err = contracts.Filled(ctx, q, contracts.Sale, values)
		return err
	})
	if err != nil {
		return err
	}
	view, err := core.Present(ctx, h.app, caller, order)
	if err != nil {
		return err
	}
	return core.OK(c, core.Obj("company", company, "store", store, "customer", customer, "order", view,
		"payments", payments, "totalInWords", InWords(dec(order.Get("total"))), "contract", contract, "nfce", nfce))
}

// authorizedNFCe is the authorized NFC-e of the sale (11 §14), for the coupon: its number, the
// access key, the QR code, the address of the consultation and whether it was issued in
// contingência off-line (11 §14.6: the DANFE says so); nil without one
func authorizedNFCe(ctx context.Context, q core.Querier, id uuid.UUID) (any, error) {
	var series, number, key, qr, consult *string
	var environment string
	var authorized *time.Time
	var contingency bool
	err := q.QueryRow(ctx, `select series, number, access_key, qr_code, consult_url, environment, authorized_at,
		contingency is not null from fiscal_document where tenant_id = $1 and source_type = 'sales_order' and source_id = $2 and kind = 'nfce'
		and status = 'authorized' order by created_at desc limit 1`, q.TenantID(), id).
		Scan(&series, &number, &key, &qr, &consult, &environment, &authorized, &contingency)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return core.Obj("series", series, "number", number, "accessKey", key, "qrCode", qr, "consultUrl", consult,
		"environment", environment, "authorizedAt", authorized, "contingency", contingency), nil
}

type payment struct {
	method       any
	installments any
	amount       decimal.Decimal
}

// contractValues are the fields of the contract of sale (04 §8.1): the company, the store,
// the customer (as on the sale: consumer final without one) and the sale
func contractValues(ctx context.Context, q core.Querier, order *core.Record, paid []payment) (contracts.Values, error) {
	values := contracts.Values{}
	contracts.Today(time.Now(), values)
	if err := contracts.Company(ctx, q, values); err != nil {
		return nil, err
	}
	if err := contracts.Store(ctx, q, uuidOf(order.Get("storeId")), values); err != nil {
		return nil, err
	}
	if err := contracts.Customer(ctx, q, uuidOf(order.Get("customerId")), values); err != nil {
		return nil, err
	}
	// The name and the document on the sale
	if name, _ := order.Text("customerName"); name != "" {
		values["cliente.nome"] = name
	} else if values["cliente.nome"] == "" {
		values["cliente.nome"] = "Consumidor final"
	}
	if document, _ := order.Text("customerDocument"); document != "" {
		values["cliente.documento"] = contracts.Document(document)
	}
	values["venda.numero"], _ = order.Text("code")
	values["venda.data"] = contracts.Day(order.Get("issueDate"))
	values["venda.entrega"] = contracts.Day(order.Get("deliveryDate"))
	child := &Order.Children[0]
	var items []string
	for _, row := range order.Children[0] {
		quantity := strings.ReplaceAll(dec(row.Get(child, "quantity")).String(), ".", ",")
		unit, _ := row.Get(child, "unitCode").(string)
		description, _ := row.Get(child, "description").(string)
		items = append(items, strings.Join(strings.Fields(quantity+" "+unit+" "+description), " "))
	}
	values["venda.itens"] = strings.Join(items, "; ")
	var methods []string
	for _, p := range paid {
		name, _ := p.method.(string)
		if n, _ := p.installments.(int64); n > 1 {
			name += fmt.Sprintf(" em %dx", n)
		}
		methods = append(methods, strings.TrimSpace(name)+": "+contracts.Money(p.amount))
	}
	values["venda.pagamento"] = strings.Join(methods, "; ")
	values["venda.total"] = contracts.Money(dec(order.Get("total")))
	values["venda.total_extenso"] = InWords(dec(order.Get("total")))
	return values, nil
}

// ExpiryLock is the advisory lock of the expiry of the quotes
const ExpiryLock = 1101

// ExpireQuotes makes the quotes past their validity expired (04 §11.3), every hour, for
// every company. A direct update: it makes no revision, as a job of the system.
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
	if err := rows.Err(); err != nil {
		return 0, core.DBErr(err)
	}
	var expired int64
	for _, company := range companies {
		// As the day ends in São Paulo
		tag, err := tx.Exec(ctx, `update sales_order set status = 'expired', updated_at = now()
			where tenant_id = $1 and status = 'quote' and valid_until < (now() at time zone 'America/Sao_Paulo')::date`, company)
		if err != nil {
			return expired, core.DBErr(err)
		}
		if tag.RowsAffected() > 0 {
			if err := core.NotifyChanges(ctx, tx, company, "sales_order"); err != nil {
				return expired, err
			}
		}
		expired += tag.RowsAffected()
	}
	return expired, core.DBErr(tx.Commit(ctx))
}

func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	g := e.Group("/v1/sales-orders")
	g.POST("/calculate", h.calculate)
	// The operation is in custom.json; its answer, an order not saved, is generated from Order
	g.Document("POST", "/calculate", core.Doc{Schemas: Order.Drafts()})
	g.POST("/:id/quote", h.quote)
	g.POST("/:id/confirm", h.confirm)
	g.POST("/:id/complete", h.completeOrder)
	g.POST("/:id/cancel", h.cancel)
	g.POST("/:id/review", h.review)
	g.POST("/:id/duplicate", h.duplicate)
	g.GET("/:id/print", h.printOrder)
	core.Routes(app, g, &Order)
	cashRoutes(app, e.Group("/v1/cash-sessions"))
}
