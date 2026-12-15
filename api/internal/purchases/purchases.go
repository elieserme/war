// Package purchases is the purchases (04 §7, §11.1, §11.5): orders to suppliers and receipts
// of goods. The totals are always computed by the server: item total = round2(quantity ×
// unitCost) − discount; document total = subtotal − discounts + freight + other costs.
// Confirming a receipt moves the stock in at the cost of each item with its share of freight
// and other costs, updates the product costs (and the sale price when asked), the received
// quantities of the order and makes the payable.
package purchases

import (
	"fmt"
	"strings"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/finance"
	"decisao/internal/registers"
	"decisao/internal/stock"
)

var (
	moneyRules    = []core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(13, 2)}
	quantityRules = []core.Rule{core.NotNull, core.DecimalMin("0", false), core.DigitsRule(11, 4)}
	costRules     = []core.Rule{core.NotNull, core.DecimalMin("0", true), core.DigitsRule(11, 4)}
)

func scale(d decimal.Decimal, places int32) decimal.Decimal { return d.Round(places) }

var Order = core.Spec{
	Entity:     "PurchaseOrder",
	Table:      "purchase_order",
	Permission: "purchase_orders",
	StoreField: "storeId",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// PC-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("supplierId", "supplier_id", core.UUID).With(core.NotNull),
		core.F("storeId", "store_id", core.UUID).With(core.NotNull),
		// Where the goods go; the default warehouse of the store when not given
		core.F("warehouseId", "warehouse_id", core.UUID),
		// draft, sent, partially_received, received or cancelled
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("draft", "sent", "partially_received", "received", "cancelled").Or("draft"),
		core.F("issueDate", "issue_date", core.DateKind).Today(),
		core.F("expectedDate", "expected_date", core.DateKind),
		core.F("paymentTermId", "payment_term_id", core.UUID),
		// Σ round2(quantity × unitCost)
		core.Dec("subtotal", "subtotal", 2).In(core.ReadOnly).Value("0.00"),
		// Σ discount of the items
		core.Dec("discountAmount", "discount_amount", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("freightAmount", "freight_amount", 2).With(moneyRules...).Or("0.00"),
		core.Dec("otherCosts", "other_costs", 2).With(moneyRules...).Or("0.00"),
		// subtotal − discountAmount + freightAmount + otherCosts
		core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
		core.F("internalNotes", "internal_notes", core.Text).With(core.Max(5000)),
		core.F("sentAt", "sent_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelledAt", "cancelled_at", core.InstantKind).In(core.ReadOnly),
		core.F("cancelReason", "cancel_reason", core.Text).In(core.ReadOnly),
	},
	Children: []core.Child{{
		Name: "items", Table: "purchase_order_item", ParentColumn: "purchase_order_id", Order: "line, id",
		Fields: []core.Field{
			// 1, 2, ...: the position in the order
			core.F("line", "line", core.SmallInt).In(core.ReadOnly).Value(0),
			core.F("productId", "product_id", core.UUID).With(core.NotNull),
			// Snapshot of the product name when blank
			core.F("description", "description", core.Text).With(core.Max(255)),
			core.F("supplierSku", "supplier_sku", core.Text).With(core.Max(60)),
			core.Dec("quantity", "quantity", 4).With(quantityRules...),
			// Accumulated by the confirmed receipts
			core.Dec("receivedQuantity", "received_quantity", 4).In(core.ReadOnly).Value("0.0000"),
			core.Dec("unitCost", "unit_cost", 4).With(costRules...),
			core.Dec("discountAmount", "discount_amount", 2).With(moneyRules...).Or("0.00"),
			// round2(quantity × unitCost) − discountAmount
			core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
		},
		Rules: []core.Rule{core.NotEmpty, core.Max(500)},
	}},
	Search: []string{"code", "notes"},
	Hooks:  orderHooks{},
}

var Receipt = core.Spec{
	Entity:     "PurchaseReceipt",
	Table:      "purchase_receipt",
	Permission: "purchase_receipts",
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// REC-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		// null: a receipt without an order
		core.F("purchaseOrderId", "purchase_order_id", core.UUID),
		core.F("supplierId", "supplier_id", core.UUID).With(core.NotNull),
		core.F("warehouseId", "warehouse_id", core.UUID).With(core.NotNull),
		// draft, confirmed or cancelled
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("draft", "confirmed", "cancelled").Or("draft"),
		// Invoice (NF-e) of the supplier
		core.F("invoiceNumber", "invoice_number", core.Text).With(core.Max(20)),
		core.F("invoiceSeries", "invoice_series", core.Text).With(core.Max(5)),
		core.F("invoiceKey", "invoice_key", core.Text).With(core.PatternMsg("[0-9]{44}", "A chave de acesso tem 44 dígitos.")).
			As(core.DigitsTransform),
		core.F("invoiceDate", "invoice_date", core.DateKind),
		core.F("receivedAt", "received_at", core.InstantKind).In(core.ReadOnly),
		core.Dec("subtotal", "subtotal", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("discountAmount", "discount_amount", 2).In(core.ReadOnly).Value("0.00"),
		core.Dec("freightAmount", "freight_amount", 2).With(moneyRules...).Or("0.00"),
		core.Dec("otherCosts", "other_costs", 2).With(moneyRules...).Or("0.00"),
		core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
		// On confirm, a payable title with the installments of paymentTermId
		core.F("generatePayable", "generate_payable", core.Bool).With(core.NotNull).Or(true),
		core.F("paymentTermId", "payment_term_id", core.UUID),
		// Category of the payable; "Compras de mercadorias" when not given
		core.F("financialCategoryId", "financial_category_id", core.UUID),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
	},
	Children: []core.Child{{
		Name: "items", Table: "purchase_receipt_item", ParentColumn: "receipt_id", Order: "id",
		Fields: []core.Field{
			// The item of the order it receives, when the receipt is of an order
			core.F("purchaseOrderItemId", "purchase_order_item_id", core.UUID),
			core.F("productId", "product_id", core.UUID).With(core.NotNull),
			// Snapshot of the product name when blank
			core.F("description", "description", core.Text).With(core.Max(255)),
			core.Dec("quantity", "quantity", 4).With(quantityRules...),
			core.Dec("unitCost", "unit_cost", 4).With(costRules...),
			core.Dec("discountAmount", "discount_amount", 2).With(moneyRules...).Or("0.00"),
			// Share of the freight and other costs, by the value of the item
			core.Dec("apportionedCosts", "apportioned_costs", 2).In(core.ReadOnly).Value("0.00"),
			core.Dec("total", "total", 2).In(core.ReadOnly).Value("0.00"),
			// On confirm, the product gets newSalePrice
			core.F("updateSalePrice", "update_sale_price", core.Bool).With(core.NotNull).Or(false),
			core.Dec("newSalePrice", "new_sale_price", 2).With(core.DecimalMin("0", true), core.DigitsRule(13, 2)),
			// Of a product tracked by lot or serial: [{code, quantity, expirationDate,
			// manufacturingDate}], adding to the quantity; required to confirm
			core.F("lots", "lots", core.JSONKind).ListOf("LotInput").OrEmpty(),
		},
		Rules: []core.Rule{core.NotEmpty, core.Max(500)},
	}},
	Search: []string{"code", "invoiceNumber", "invoiceKey"},
	Hooks:  receiptHooks{},
}

func orderItems() *core.Child   { return &Order.Children[0] }
func receiptItems() *core.Child { return &Receipt.Children[0] }

func uuidOf(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

func dec(v any) decimal.Decimal { d, _ := v.(decimal.Decimal); return d }

func requireSupplier(tx *core.Tx, id *uuid.UUID) error {
	var found *core.Record
	if id != nil {
		var err error
		if found, err = core.Find(tx.Ctx(), tx, &registers.Partner, *id, false); err != nil {
			return err
		}
	}
	if found == nil {
		return core.Invalid("supplierId", "Fornecedor não encontrado.")
	}
	if !found.Bool("isSupplier") || !found.Bool("active") {
		return core.Invalid("supplierId", "O parceiro não é um fornecedor ativo.")
	}
	return nil
}

// productName is the name of the product of the item, 422 when there is none
func productName(tx *core.Tx, id *uuid.UUID, index int) (string, error) {
	field := fmt.Sprintf("items[%d].productId", index)
	if id == nil {
		return "", core.Invalid(field, "Produto não encontrado.")
	}
	var name string
	err := tx.Row("select name from product where tenant_id = $1 and id = $2", tx.Tenant, *id).Scan(&name)
	if core.IsNoRows(err) {
		return "", core.Invalid(field, "Produto não encontrado.")
	}
	return name, core.DBErr(err)
}

func requireTerm(tx *core.Tx, id *uuid.UUID) error {
	if id == nil {
		return nil
	}
	found, err := core.Exists(tx.Ctx(), tx, &registers.PaymentTerm, *id)
	if err != nil {
		return err
	}
	if !found {
		return core.Invalid("paymentTermId", "Condição de pagamento não encontrada.")
	}
	return nil
}

func gross(quantity, unitCost decimal.Decimal) decimal.Decimal {
	return scale(quantity.Mul(unitCost), 2)
}

func itemTotal(index int, quantity, unitCost, discount decimal.Decimal) (decimal.Decimal, error) {
	g := gross(quantity, unitCost)
	if discount.GreaterThan(g) {
		return decimal.Zero, core.Invalid(fmt.Sprintf("items[%d].discountAmount", index),
			"O desconto não pode ser maior que o valor do item.")
	}
	return scale(g.Sub(discount), 2), nil
}

// totals are the item totals of the document, and its subtotal, discount and total
func totals(record *core.Record, child *core.Child) error {
	subtotal, discount := decimal.Zero, decimal.Zero
	for i := range record.Children[0] {
		row := &record.Children[0][i]
		quantity, cost, itemDiscount := dec(row.Get(child, "quantity")), dec(row.Get(child, "unitCost")), dec(row.Get(child, "discountAmount"))
		total, err := itemTotal(i, quantity, cost, itemDiscount)
		if err != nil {
			return err
		}
		row.Set(child, "total", total)
		subtotal = subtotal.Add(gross(quantity, cost))
		discount = discount.Add(itemDiscount)
	}
	total := subtotal.Sub(discount).Add(dec(record.Get("freightAmount"))).Add(dec(record.Get("otherCosts")))
	record.Set("subtotal", scale(subtotal, 2))
	record.Set("discountAmount", scale(discount, 2))
	record.Set("total", scale(total, 2))
	return nil
}

func sum(list []decimal.Decimal) decimal.Decimal {
	s := decimal.Zero
	for _, d := range list {
		s = s.Add(d)
	}
	return s
}

// Apportion splits amount between the items in proportion to their totals (by quantity when
// every total is zero); the last item gets the cents left by the rounding
func Apportion(amount decimal.Decimal, totals, quantities []decimal.Decimal) []decimal.Decimal {
	weights := quantities
	if sum(totals).IsPositive() {
		weights = totals
	}
	base := sum(weights)
	given := decimal.Zero
	shares := make([]decimal.Decimal, 0, len(weights))
	for i, weight := range weights {
		var share decimal.Decimal
		switch {
		case i == len(weights)-1:
			share = amount.Sub(given)
		case base.IsZero():
			share = decimal.New(0, -2)
		default:
			share = amount.Mul(weight).DivRound(base, 2)
		}
		given = given.Add(share)
		shares = append(shares, share)
	}
	return shares
}

// receiptTotals are the totals of a receipt, with the share of freight and other costs of
// each item
func receiptTotals(receipt *core.Record) error {
	child := receiptItems()
	if err := totals(receipt, child); err != nil {
		return err
	}
	costs := dec(receipt.Get("freightAmount")).Add(dec(receipt.Get("otherCosts")))
	var itemTotals, quantities []decimal.Decimal
	for i := range receipt.Children[0] {
		row := &receipt.Children[0][i]
		itemTotals = append(itemTotals, dec(row.Get(child, "total")))
		quantities = append(quantities, dec(row.Get(child, "quantity")))
	}
	for i, share := range Apportion(costs, itemTotals, quantities) {
		receipt.Children[0][i].Set(child, "apportionedCosts", scale(share, 2))
	}
	return nil
}

// entryCost is the cost of each unit received: (item total + its share of freight and other
// costs) / quantity
func entryCost(total, apportioned, quantity decimal.Decimal) decimal.Decimal {
	return total.Add(apportioned).DivRound(quantity, 4)
}

// keepDocument is what the document keeps on a create (number, status) or from the stored one
func keepDocument(tx *core.Tx, record, existing *core.Record, key string, nulls ...string) error {
	if existing != nil {
		return core.RequireEditable(existing, "draft")
	}
	numbered, err := core.Number(tx, record, key)
	if err != nil || !numbered {
		return err
	}
	record.Set("status", "draft")
	for _, name := range nulls {
		record.Set(name, nil)
	}
	return nil
}

func blank(v any) bool {
	s, ok := v.(string)
	return !ok || strings.TrimSpace(s) == ""
}

type orderHooks struct{ core.NoHooks }

func (orderHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if err := keepDocument(tx, record, existing, "purchase_order", "sentAt", "cancelledAt", "cancelReason"); err != nil {
		return err
	}
	if err := requireSupplier(tx, uuidOf(record.Get("supplierId"))); err != nil {
		return err
	}
	if err := stock.ResolveStoreWarehouse(tx, record, false, "O depósito deve ser da loja do pedido."); err != nil {
		return err
	}
	if err := requireTerm(tx, uuidOf(record.Get("paymentTermId"))); err != nil {
		return err
	}
	expected, ok1 := record.Get("expectedDate").(core.Date)
	issue, ok2 := record.Get("issueDate").(core.Date)
	if ok1 && ok2 && expected.Before(issue.Time) {
		return core.Invalid("expectedDate", "A previsão deve ser depois da emissão.")
	}
	child := orderItems()
	for i := range record.Children[0] {
		row := &record.Children[0][i]
		name, err := productName(tx, uuidOf(row.Get(child, "productId")), i)
		if err != nil {
			return err
		}
		row.Set(child, "line", int64(i+1))
		if blank(row.Get(child, "description")) {
			row.Set(child, "description", name)
		}
		row.Set(child, "receivedQuantity", decimal.New(0, -4))
	}
	return totals(record, child)
}

func (orderHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	return core.RequireEditable(record, "draft")
}

type handlers struct{ app *core.App }

// send is draft -> sent
func (h handlers) send(c fiber.Ctx) error {
	a, err := core.BeginAction(h.app, c, &Order, "purchase_orders.approve")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "draft" {
		return core.InvalidStatus(status, "enviar")
	}
	a.Record.Set("status", "sent")
	a.Record.Set("sentAt", a.Tx.Now)
	return a.Finish(h.app, c)
}

// cancelOrder: only without confirmed receipts; its draft receipts can no longer be confirmed
func (h handlers) cancelOrder(c fiber.Ctx) error {
	if _, err := h.app.Authenticate(c); err != nil {
		return err
	}
	reason, err := core.ReadReason(c, "cancel", 1000)
	if err != nil {
		return err
	}
	a, err := core.BeginAction(h.app, c, &Order, "purchase_orders.approve")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "draft" && status != "sent" {
		return core.InvalidStatus(status, "cancelar")
	}
	a.Record.Set("status", "cancelled")
	a.Record.Set("cancelledAt", a.Tx.Now)
	a.Record.Set("cancelReason", reason)
	return a.Finish(h.app, c)
}

// receive makes a draft receipt of what is still to be received, in the order's warehouse;
// the freight and other costs of the order come with the first receipt
func (h handlers) receive(c fiber.Ctx) error {
	a, err := core.BeginAction(h.app, c, &Order, "purchase_receipts.create")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "sent" && status != "partially_received" {
		return core.InvalidStatus(status, "receber")
	}
	order, tx := a.Record, a.Tx
	var confirmed bool
	if err := tx.Row("select exists (select 1 from purchase_receipt where tenant_id = $2 and purchase_order_id = $1 and status = 'confirmed')",
		order.Id(), tx.Tenant).Scan(&confirmed); err != nil {
		return core.DBErr(err)
	}
	receipt := core.EmptyRecord(&Receipt)
	id := core.NewID()
	receipt.ID = &id
	if _, err := core.Number(tx, receipt, "purchase_receipt"); err != nil {
		return err
	}
	receipt.Set("purchaseOrderId", order.Id())
	for _, name := range []string{"supplierId", "warehouseId", "paymentTermId"} {
		receipt.Set(name, order.Get(name))
	}
	for _, name := range []string{"freightAmount", "otherCosts"} {
		if confirmed {
			receipt.Set(name, decimal.New(0, -2))
		} else {
			receipt.Set(name, dec(order.Get(name)))
		}
	}
	from, to := orderItems(), receiptItems()
	for _, item := range order.Children[0] {
		quantity := dec(item.Get(from, "quantity"))
		left := quantity.Sub(dec(item.Get(from, "receivedQuantity")))
		if !left.IsPositive() {
			continue
		}
		row := to.Row()
		rowID := core.NewID()
		row.ID = &rowID
		if item.ID != nil {
			row.Set(to, "purchaseOrderItemId", *item.ID)
		}
		for _, name := range []string{"productId", "description", "unitCost"} {
			row.Set(to, name, item.Get(from, name))
		}
		row.Set(to, "quantity", scale(left, 4))
		// The discount of the order item, in proportion to what is left
		row.Set(to, "discountAmount", dec(item.Get(from, "discountAmount")).Mul(left).DivRound(quantity, 2))
		receipt.Children[0] = append(receipt.Children[0], row)
	}
	if err := receiptTotals(receipt); err != nil {
		return err
	}
	if err := core.Insert(tx, receipt); err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	view, err := core.Answer(c.Context(), h.app, a.Caller, &Receipt, id)
	if err != nil {
		return err
	}
	return core.Created(c, view, core.OriginOf(c).Base()+"/v1/purchase-receipts/"+id.String())
}

type receiptHooks struct{ core.NoHooks }

func (receiptHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if err := keepDocument(tx, record, existing, "purchase_receipt", "receivedAt"); err != nil {
		return err
	}
	supplier := uuidOf(record.Get("supplierId"))
	if err := requireSupplier(tx, supplier); err != nil {
		return err
	}
	if err := stock.RequireWarehouse(tx, uuidOf(record.Get("warehouseId")), "warehouseId"); err != nil {
		return err
	}
	if err := requireTerm(tx, uuidOf(record.Get("paymentTermId"))); err != nil {
		return err
	}
	if category := uuidOf(record.Get("financialCategoryId")); category != nil {
		found, err := core.Find(tx.Ctx(), tx, &finance.Category, *category, false)
		if err != nil {
			return err
		}
		kind := ""
		if found != nil {
			kind, _ = found.Text("kind")
		}
		if kind != "expense" {
			return core.Invalid("financialCategoryId", "Informe uma categoria de despesa.")
		}
	}
	var order *core.Record
	if id := uuidOf(record.Get("purchaseOrderId")); id != nil {
		var err error
		if order, err = core.Find(tx.Ctx(), tx, &Order, *id, false); err != nil {
			return err
		}
		if order == nil {
			return core.Invalid("purchaseOrderId", "Pedido de compra não encontrado.")
		}
		if of := uuidOf(order.Get("supplierId")); of == nil || *of != *supplier {
			return core.Invalid("supplierId", "O fornecedor deve ser o do pedido.")
		}
	}
	child := receiptItems()
	for i := range record.Children[0] {
		row := &record.Children[0][i]
		product := uuidOf(row.Get(child, "productId"))
		name, err := productName(tx, product, i)
		if err != nil {
			return err
		}
		if blank(row.Get(child, "description")) {
			row.Set(child, "description", name)
		}
		if orderItem := uuidOf(row.Get(child, "purchaseOrderItemId")); orderItem != nil {
			matches := false
			if order != nil {
				for _, each := range order.Children[0] {
					p := uuidOf(each.Get(orderItems(), "productId"))
					if each.ID != nil && *each.ID == *orderItem && p != nil && *p == *product {
						matches = true
					}
				}
			}
			if !matches {
				return core.Invalid(fmt.Sprintf("items[%d].purchaseOrderItemId", i), "Item do pedido não encontrado para este produto.")
			}
		}
		if update, _ := row.Get(child, "updateSalePrice").(bool); update && row.Get(child, "newSalePrice") == nil {
			return core.Invalid(fmt.Sprintf("items[%d].newSalePrice", i), "Informe o novo preço de venda.")
		}
	}
	if err := stock.CheckItemLots(tx, record, 0, false, nil); err != nil {
		return err
	}
	return receiptTotals(record)
}

func (receiptHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	return core.RequireEditable(record, "draft")
}

// lockOrder is the order of the receipt, locked: as stored and a copy to change; nil without
// an order
func lockOrder(tx *core.Tx, receipt *core.Record) (*core.Record, *core.Record, error) {
	id := uuidOf(receipt.Get("purchaseOrderId"))
	if id == nil {
		return nil, nil, nil
	}
	order, err := core.Find(tx.Ctx(), tx, &Order, *id, true)
	if err != nil || order == nil {
		return nil, nil, err
	}
	return order, order.Clone(), nil
}

// receiveQuantities adds (sign 1) or takes back (sign -1) the received quantities of the
// order and updates its status
func receiveQuantities(order, receipt *core.Record, sign int64) error {
	from, items := receiptItems(), orderItems()
	for i, row := range receipt.Children[0] {
		orderItem := uuidOf(row.Get(from, "purchaseOrderItemId"))
		if orderItem == nil {
			continue
		}
		for n := range order.Children[0] {
			item := &order.Children[0][n]
			if item.ID == nil || *item.ID != *orderItem {
				continue
			}
			quantity, received := dec(item.Get(items, "quantity")), dec(item.Get(items, "receivedQuantity"))
			next := received.Add(dec(row.Get(from, "quantity")).Mul(decimal.NewFromInt(sign)))
			if next.GreaterThan(quantity) {
				return core.Invalid(fmt.Sprintf("items[%d].quantity", i),
					fmt.Sprintf("Recebimento maior que o saldo do pedido (%s).", quantity.Sub(received).String()))
			}
			item.Set(items, "receivedQuantity", scale(decimal.Max(next, decimal.Zero), 4))
			break
		}
	}
	all, any := true, false
	for _, row := range order.Children[0] {
		received := dec(row.Get(items, "receivedQuantity"))
		all = all && received.GreaterThanOrEqual(dec(row.Get(items, "quantity")))
		any = any || received.IsPositive()
	}
	switch {
	case all:
		order.Set("status", "received")
	case any:
		order.Set("status", "partially_received")
	default:
		order.Set("status", "sent")
	}
	return nil
}

// confirm moves the stock in, the costs and the order: draft -> confirmed
func (h handlers) confirm(c fiber.Ctx) error {
	a, err := core.BeginAction(h.app, c, &Receipt, "purchase_receipts.confirm")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "draft" {
		return core.InvalidStatus(status, "confirmar")
	}
	receipt, tx := a.Record, a.Tx
	stored, changed, err := lockOrder(tx, receipt)
	if err != nil {
		return err
	}
	if stored != nil {
		if status, _ := stored.Text("status"); status != "sent" && status != "partially_received" {
			code, _ := stored.Text("code")
			return core.Conflict("invalid_status", fmt.Sprintf("O pedido %s está em %s e não pode ser recebido.", code, status))
		}
	}
	if err := stock.RequireWarehouse(tx, uuidOf(receipt.Get("warehouseId")), "warehouseId"); err != nil {
		return err
	}
	if err := receiptTotals(receipt); err != nil {
		return err
	}
	if stored != nil {
		if err := receiveQuantities(changed, receipt, 1); err != nil {
			return err
		}
		if err := core.Write(tx, stored, changed); err != nil {
			return err
		}
	}
	child := receiptItems()
	type productPriceUpdate struct {
		cost            decimal.Decimal
		updateSalePrice bool
		newSalePrice    any
	}
	updates := map[uuid.UUID]productPriceUpdate{}
	var productIDs []uuid.UUID
	var lines []stock.Line
	for _, row := range receipt.Children[0] {
		quantity := dec(row.Get(child, "quantity"))
		cost := entryCost(dec(row.Get(child, "total")), dec(row.Get(child, "apportionedCosts")), quantity)
		product := *uuidOf(row.Get(child, "productId"))
		line := stock.NewLine(product, &quantity)
		line.UnitCost = &cost
		line.Lots = stock.ItemLots(child, &row)
		lines = append(lines, line)
		update, _ := row.Get(child, "updateSalePrice").(bool)
		if _, seen := updates[product]; !seen {
			productIDs = append(productIDs, product)
		}
		updates[product] = productPriceUpdate{
			cost:            cost,
			updateSalePrice: update,
			newSalePrice:    row.Get(child, "newSalePrice"),
		}
	}
	// MoveLines first so locks follow global stock_balance -> product order (no AB-BA deadlock).
	warehouse := *uuidOf(receipt.Get("warehouseId"))
	if _, err := stock.MoveLines(tx, warehouse, stock.In, stock.SourceOf("purchase", "purchase_receipt", receipt.Id()), lines, false); err != nil {
		return err
	}
	if len(productIDs) > 0 {
		existingProducts, err := core.Records(tx.Ctx(), tx, &registers.Product, func(q *core.Query) {
			q.Push(" and id = any(").Bind(productIDs).Push(") order by id for update")
		})
		if err != nil {
			return err
		}
		updatedProducts := make([]*core.Record, len(existingProducts))
		for i, existing := range existingProducts {
			u := updates[existing.Id()]
			updated := existing.Clone()
			updated.Set("costPrice", u.cost)
			if u.updateSalePrice {
				updated.Set("salePrice", u.newSalePrice)
			}
			updatedProducts[i] = updated
		}
		if err := core.WriteAll(tx, existingProducts, updatedProducts); err != nil {
			return err
		}
	}
	if generate, _ := receipt.Get("generatePayable").(bool); generate {
		if err := payable(tx, receipt); err != nil {
			return err
		}
	}
	receipt.Set("status", "confirmed")
	receipt.Set("receivedAt", tx.Now)
	return a.Finish(h.app, c)
}

// payable is the payable of the receipt (04 §11.5): installments by the term from the
// invoice date (or today), in the category given or "Compras de mercadorias"
func payable(tx *core.Tx, receipt *core.Record) error {
	category := uuidOf(receipt.Get("financialCategoryId"))
	if category == nil {
		var err error
		if category, err = finance.CategoryByCode(tx, finance.PurchasesCategory); err != nil {
			return err
		}
	}
	if category == nil {
		return core.Invalid("financialCategoryId", "Informe a categoria da conta a pagar.")
	}
	total := dec(receipt.Get("total"))
	if !total.IsPositive() {
		return nil
	}
	start := core.Today()
	if date, ok := receipt.Get("invoiceDate").(core.Date); ok {
		start = date.Time
	}
	dues := []finance.Due{{DueDate: start, Amount: total}}
	if term := uuidOf(receipt.Get("paymentTermId")); term != nil {
		installments, found, err := finance.TermInstallments(tx, *term)
		if err != nil {
			return err
		}
		if found {
			if dues, err = finance.Split(total, installments, start); err != nil {
				return err
			}
		}
	}
	code, _ := receipt.Text("code")
	description := "Compra " + code
	var invoice *string
	if number, ok := receipt.Text("invoiceNumber"); ok {
		invoice = &number
		description = fmt.Sprintf("Compra %s (NF %s)", code, number)
	}
	var store *uuid.UUID
	var storeID uuid.UUID
	err := tx.Row("select store_id from warehouse where tenant_id = $1 and id = $2", tx.Tenant, receipt.Get("warehouseId")).Scan(&storeID)
	if err == nil {
		store = &storeID
	} else if !core.IsNoRows(err) {
		return core.DBErr(err)
	}
	_, err = finance.CreateTitle(tx, finance.NewTitle{Kind: "payable", Partner: uuidOf(receipt.Get("supplierId")),
		Description: description, Category: category, Store: store, SourceType: "purchase_receipt",
		SourceID: receipt.Id(), Dues: dues, DocumentNumber: invoice})
	return err
}

// cancelReceipt: a confirmed receipt takes its goods back out (409 insufficient_stock when
// they were used)
func (h handlers) cancelReceipt(c fiber.Ctx) error {
	a, err := core.BeginAction(h.app, c, &Receipt, "purchase_receipts.confirm")
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	receipt, tx := a.Record, a.Tx
	switch status := a.Status(); status {
	case "confirmed":
		stored, changed, err := lockOrder(tx, receipt)
		if err != nil {
			return err
		}
		if stored != nil {
			if err := receiveQuantities(changed, receipt, -1); err != nil {
				return err
			}
			if err := core.Write(tx, stored, changed); err != nil {
				return err
			}
		}
		code, _ := receipt.Text("code")
		notes := "Cancelamento de " + code
		child := receiptItems()
		// Exits take the current average cost (04 §11.2)
		var lines []stock.Line
		for _, row := range receipt.Children[0] {
			quantity := dec(row.Get(child, "quantity"))
			line := stock.NewLine(*uuidOf(row.Get(child, "productId")), &quantity)
			line.Notes = &notes
			line.Lots = stock.ItemLots(child, &row)
			lines = append(lines, line)
		}
		warehouse := *uuidOf(receipt.Get("warehouseId"))
		source := stock.SourceOf("reversal", "purchase_receipt", receipt.Id())
		source.LotsOptional = true
		if _, err := stock.MoveLines(tx, warehouse, stock.Out, source, lines, false); err != nil {
			return err
		}
		// The payable goes with it, unless something was paid (reverse it first)
		titles, err := core.Records(tx.Ctx(), tx, &finance.Title, func(q *core.Query) {
			q.Push(" and source_type = 'purchase_receipt' and source_id = ").Bind(receipt.Id()).Push(" order by id for update")
		})
		if err != nil {
			return err
		}
		for _, title := range titles {
			changed := title.Clone()
			if err := finance.Cancel(changed, &notes, tx.Now); err != nil {
				return err
			}
			if err := core.Write(tx, title, changed); err != nil {
				return err
			}
		}
	case "draft":
	default:
		return core.InvalidStatus(status, "cancelar")
	}
	receipt.Set("status", "cancelled")
	return a.Finish(h.app, c)
}

func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	orders := e.Group("/v1/purchase-orders")
	orders.POST("/:id/send", h.send)
	orders.POST("/:id/cancel", h.cancelOrder)
	orders.POST("/:id/receive", h.receive)
	orders.GET("/:id/print", h.printOrder)
	core.Routes(app, orders, &Order)
	receipts := e.Group("/v1/purchase-receipts")
	receipts.POST("/:id/confirm", h.confirm)
	receipts.POST("/:id/cancel", h.cancelReceipt)
	receipts.POST("/parse-nfe-xml", h.parseXML)
	receipts.POST("/nfe-by-key", h.byKey)
	receipts.POST("/import-nfe", h.importNote)
	documentImport(receipts)
	core.Routes(app, receipts, &Receipt)
}
