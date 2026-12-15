package stock

import (
	"context"
	"fmt"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// Transfers between warehouses and inventory counts (04 §6, §11.2): documents with a number
// and a status, each guarded by one permission for every action (stock.transfer,
// stock.inventory).

const (
	transferGuard  = "stock.transfer"
	inventoryGuard = "stock.inventory"
)

var Transfer = core.Spec{
	Entity:     "StockTransfer",
	Table:      "stock_transfer",
	Permission: "stock",
	Guard:      transferGuard,
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// TRF-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("fromWarehouseId", "from_warehouse_id", core.UUID).With(core.NotNull),
		core.F("toWarehouseId", "to_warehouse_id", core.UUID).With(core.NotNull),
		// draft, completed or cancelled
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("draft", "completed", "cancelled").Or("draft"),
		core.F("completedAt", "completed_at", core.InstantKind).In(core.ReadOnly),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
	},
	Children: []core.Child{{
		Name: "items", Table: "stock_transfer_item", ParentColumn: "transfer_id", Order: "id",
		Fields: []core.Field{
			core.F("productId", "product_id", core.UUID).With(core.NotNull),
			core.Dec("quantity", "quantity", 4).With(core.NotNull, core.DecimalMin("0", false), core.DigitsRule(11, 4)),
			// Of a product tracked by lot or serial: [{code, quantity}], adding to the quantity;
			// required to complete
			core.F("lots", "lots", core.JSONKind).ListOf("LotInput").OrEmpty(),
		},
		Rules: []core.Rule{core.NotEmpty, core.Max(500)},
	}},
	Search: []string{"code", "notes"},
	Hooks:  transferHooks{},
}

func uuidPtr(v any) *uuid.UUID {
	if id, ok := v.(uuid.UUID); ok {
		return &id
	}
	return nil
}

func decimalPtr(v any) *decimal.Decimal {
	if d, ok := v.(decimal.Decimal); ok {
		return &d
	}
	return nil
}

func uuidOf(v any) uuid.UUID { id, _ := v.(uuid.UUID); return id }

// checkItems is 422 unless the product of each item is stocked and not repeated; a count
// takes no product tracked by lot or serial (its stock is counted by an adjustment with lots)
func checkItems(tx *core.Tx, record *core.Record, document string) error {
	child := &record.Spec.Children[0]
	ids := make([]uuid.UUID, len(record.Children[0]))
	for i, item := range record.Children[0] {
		ids[i] = uuidOf(item.Get(child, "productId"))
	}
	products, err := Products(tx, ids)
	if err != nil {
		return err
	}
	seen := map[uuid.UUID]bool{}
	for i, id := range ids {
		field := fmt.Sprintf("items[%d].productId", i)
		product := products[id]
		if product == nil {
			return core.Invalid(field, "Produto não encontrado.")
		}
		if !product.ControlsStock {
			return core.Invalid(field, product.SKU+" não controla estoque.")
		}
		if seen[id] {
			return core.Invalid(field, "Produto repetido na "+document+".")
		}
		if document == "contagem" && product.Tracked() {
			return core.Invalid(field, product.SKU+" é rastreado por lote ou série: ajuste o estoque dele informando os lotes.")
		}
		seen[id] = true
	}
	return nil
}

type transferHooks struct{ core.NoHooks }

func (transferHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if existing != nil {
		if err := core.RequireEditable(existing, "draft"); err != nil {
			return err
		}
	} else if numbered, err := core.Number(tx, record, "stock_transfer"); err != nil {
		return err
	} else if numbered {
		record.Set("status", "draft")
		record.Set("completedAt", nil)
	}
	from, to := uuidPtr(record.Get("fromWarehouseId")), uuidPtr(record.Get("toWarehouseId"))
	if err := RequireWarehouse(tx, from, "fromWarehouseId"); err != nil {
		return err
	}
	if err := RequireWarehouse(tx, to, "toWarehouseId"); err != nil {
		return err
	}
	if *from == *to {
		return core.Invalid("toWarehouseId", "O destino deve ser outro depósito.")
	}
	if err := checkItems(tx, record, "transferência"); err != nil {
		return err
	}
	return CheckItemLots(tx, record, 0, false, nil)
}

func (transferHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	return core.RequireEditable(record, "draft")
}

// transferLines are the lines of the items of a transfer
func transferLines(record *core.Record) []Line {
	child := &Transfer.Children[0]
	var lines []Line
	for _, row := range record.Children[0] {
		line := NewLine(uuidOf(row.Get(child, "productId")), decimalPtr(row.Get(child, "quantity")))
		line.Lots = ItemLots(child, &row)
		lines = append(lines, line)
	}
	return lines
}

type documents struct{ app *core.App }

// complete moves the stock out of the origin at its average cost and into the destination
// with that cost: draft -> completed
func (d documents) complete(c fiber.Ctx) error {
	a, err := core.BeginAction(d.app, c, &Transfer, transferGuard)
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "draft" {
		return core.InvalidStatus(status, "concluir")
	}
	transfer, tx := a.Record, a.Tx
	from, to := uuidPtr(transfer.Get("fromWarehouseId")), uuidPtr(transfer.Get("toWarehouseId"))
	if err := RequireWarehouse(tx, from, "fromWarehouseId"); err != nil {
		return err
	}
	if err := RequireWarehouse(tx, to, "toWarehouseId"); err != nil {
		return err
	}
	lines := transferLines(transfer)
	// Lock both origin and destination balances in deterministic (warehouse_id, product_id) order
	// so concurrent A->B and B->A transfers never deadlock.
	products, err := Products(tx, productsOf(lines))
	if err != nil {
		return err
	}
	var keys []BalanceKey
	for _, line := range lines {
		if p := products[line.Product]; p != nil && p.Stocked() {
			keys = append(keys, BalanceKey{Warehouse: *from, Product: line.Product}, BalanceKey{Warehouse: *to, Product: line.Product})
		}
	}
	if _, err := LockBalanceKeys(tx, keys); err != nil {
		return err
	}
	outs, err := MoveLines(tx, *from, Out, SourceOf("transfer_out", "stock_transfer", transfer.Id()), lines, false)
	if err != nil {
		return err
	}
	// The destination gets the cost the origin had
	ins := make([]Line, len(lines))
	for i, line := range lines {
		ins[i] = line
		if outs[i] != nil {
			cost := outs[i].UnitCost
			ins[i].UnitCost = &cost
		}
	}
	if _, err := MoveLines(tx, *to, In, SourceOf("transfer_in", "stock_transfer", transfer.Id()), ins, false); err != nil {
		return err
	}
	transfer.Set("status", "completed")
	transfer.Set("completedAt", tx.Now)
	return a.Finish(d.app, c)
}

// cancel is draft -> cancelled (transfers), open or counting -> cancelled (counts)
func (d documents) cancel(spec *core.Spec, guard string, from ...string) fiber.Handler {
	return func(c fiber.Ctx) error {
		a, err := core.BeginAction(d.app, c, spec, guard)
		if err != nil {
			return err
		}
		defer a.Tx.Close()
		status := a.Status()
		allowed := false
		for _, s := range from {
			allowed = allowed || s == status
		}
		if !allowed {
			return core.InvalidStatus(status, "cancelar")
		}
		a.Record.Set("status", "cancelled")
		return a.Finish(d.app, c)
	}
}

func transferRoutes(app *core.App, g *core.Router) {
	d := documents{app: app}
	g.POST("/:id/complete", d.complete)
	g.POST("/:id/cancel", d.cancel(&Transfer, transferGuard, "draft"))
	core.Routes(app, g, &Transfer)
}

// Inventory is the count of a warehouse: open, counting (after the snapshot of the balances),
// then closed (adjusts the differences) or cancelled
var Inventory = core.Spec{
	Entity:     "InventoryCount",
	Table:      "inventory_count",
	Permission: "inventory",
	Guard:      inventoryGuard,
	Fields: []core.Field{
		core.F("number", "number", core.BigInt).In(core.ReadOnly),
		// INV-000001
		core.F("code", "code", core.Text).In(core.ReadOnly),
		core.F("warehouseId", "warehouse_id", core.UUID).With(core.NotNull),
		// full: every product with stock control; category: those of categoryId and below;
		// selected: the items given
		core.F("scope", "scope", core.Text).With(core.NotNull, core.Pattern("full|category|selected")).Or("full"),
		core.F("categoryId", "category_id", core.UUID),
		// open, counting, closed or cancelled
		core.F("status", "status", core.Text).In(core.ReadOnly).OneOf("open", "counting", "closed", "cancelled").Or("open"),
		core.F("startedAt", "started_at", core.InstantKind).In(core.ReadOnly),
		core.F("closedAt", "closed_at", core.InstantKind).In(core.ReadOnly),
		core.F("notes", "notes", core.Text).With(core.Max(5000)),
	},
	// Expected when the count starts, counted by PUT /items
	Children: []core.Child{{
		Name: "items", Table: "inventory_count_item", ParentColumn: "inventory_count_id", Order: "id",
		Fields: []core.Field{
			core.F("productId", "product_id", core.UUID).With(core.NotNull),
			// Snapshot of the balance when the count started
			core.Dec("expectedQuantity", "expected_quantity", 4).In(core.ReadOnly),
			core.Dec("countedQuantity", "counted_quantity", 4).In(core.ReadOnly),
			core.F("countedBy", "counted_by", core.UUID).In(core.ReadOnly),
			core.F("countedAt", "counted_at", core.InstantKind).In(core.ReadOnly),
		},
		Rules: []core.Rule{core.Max(20000)},
	}},
	Search: []string{"code", "notes"},
	Hooks:  inventoryHooks{},
}

type inventoryHooks struct{ core.NoHooks }

func (inventoryHooks) Validate(tx *core.Tx, _ *core.Caller, record, existing *core.Record) error {
	if existing != nil {
		if err := core.RequireEditable(existing, "open"); err != nil {
			return err
		}
	} else if numbered, err := core.Number(tx, record, "inventory_count"); err != nil {
		return err
	} else if numbered {
		record.Set("status", "open")
		record.Set("startedAt", nil)
		record.Set("closedAt", nil)
	}
	// Nothing is counted before the count starts
	child := &Inventory.Children[0]
	for i := range record.Children[0] {
		for _, name := range []string{"expectedQuantity", "countedQuantity", "countedBy", "countedAt"} {
			record.Children[0][i].Set(child, name, nil)
		}
	}
	if err := RequireWarehouse(tx, uuidPtr(record.Get("warehouseId")), "warehouseId"); err != nil {
		return err
	}
	scope, _ := record.Text("scope")
	if scope == "category" {
		found := false
		if category := uuidPtr(record.Get("categoryId")); category != nil {
			var err error
			if found, err = core.Exists(tx.Ctx(), tx, &registers.Category, *category); err != nil {
				return err
			}
		}
		if !found {
			return core.Invalid("categoryId", "Informe uma categoria existente.")
		}
	}
	selected := scope == "selected"
	if selected == (len(record.Children[0]) == 0) {
		message := "Os itens vêm dos saldos ao iniciar a contagem."
		if selected {
			message = "Informe os produtos da contagem."
		}
		return core.Invalid("items", message)
	}
	return checkItems(tx, record, "contagem")
}

func (inventoryHooks) BeforeDelete(_ *core.Tx, record *core.Record) error {
	return core.RequireEditable(record, "open")
}

// Present adds difference = counted - expected; null while not counted
func (inventoryHooks) Present(_ context.Context, _ *core.App, _ *core.Caller, _ *core.Record, view *core.Object) error {
	items, _ := view.Get("items")
	list, _ := items.([]any)
	for _, each := range list {
		item, ok := each.(*core.Object)
		if !ok {
			continue
		}
		read := func(name string) (decimal.Decimal, bool) {
			v, _ := item.Get(name)
			text, ok := v.(string)
			if !ok {
				return decimal.Decimal{}, false
			}
			d, err := decimal.NewFromString(text)
			return d, err == nil
		}
		counted, okCounted := read("countedQuantity")
		expected, okExpected := read("expectedQuantity")
		if okCounted && okExpected {
			item.Set("difference", core.Scaled(counted.Sub(expected), 4))
		} else {
			item.Set("difference", nil)
		}
	}
	return nil
}

// warehouseBalances is the quantity of each product in the warehouse
func warehouseBalances(tx *core.Tx, warehouse uuid.UUID) (map[uuid.UUID]decimal.Decimal, error) {
	rows, err := tx.Query(tx.Ctx(), "select product_id, quantity from stock_balance where tenant_id = $1 and warehouse_id = $2", tx.Tenant, warehouse)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	balances := map[uuid.UUID]decimal.Decimal{}
	for rows.Next() {
		var product uuid.UUID
		var quantity decimal.Decimal
		if err := rows.Scan(&product, &quantity); err != nil {
			return nil, core.DBErr(err)
		}
		balances[product] = quantity
	}
	return balances, core.DBErr(rows.Err())
}

func expectedOf(balances map[uuid.UUID]decimal.Decimal, product uuid.UUID) decimal.Decimal {
	if quantity, ok := balances[product]; ok {
		return quantity
	}
	return decimal.New(0, -4)
}

// start takes the snapshot of the balances: open -> counting
func (d documents) start(c fiber.Ctx) error {
	a, err := core.BeginAction(d.app, c, &Inventory, inventoryGuard)
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "open" {
		return core.InvalidStatus(status, "iniciar")
	}
	count, tx := a.Record, a.Tx
	warehouse := uuidPtr(count.Get("warehouseId"))
	if err := RequireWarehouse(tx, warehouse, "warehouseId"); err != nil {
		return err
	}
	child := &Inventory.Children[0]
	var products []uuid.UUID
	scope, _ := count.Text("scope")
	if scope == "selected" {
		for _, row := range count.Children[0] {
			if id := uuidPtr(row.Get(child, "productId")); id != nil {
				products = append(products, *id)
			}
		}
	} else {
		q := core.NewQuery("select id from product where tenant_id = ")
		q.Tenant = tx.Tenant
		q.BindTenant().Push(" and controls_stock and active and tracking = 'none'")
		if scope == "category" {
			q.Push(" and category_id in ")
			registers.PushSubcategories(q, uuidOf(count.Get("categoryId")))
		}
		q.Push(" order by name")
		rows, err := tx.Query(tx.Ctx(), q.SQL(), q.Args...)
		if err != nil {
			return core.DBErr(err)
		}
		for rows.Next() {
			var id uuid.UUID
			if err := rows.Scan(&id); err != nil {
				rows.Close()
				return core.DBErr(err)
			}
			products = append(products, id)
		}
		rows.Close()
		if err := rows.Err(); err != nil {
			return core.DBErr(err)
		}
	}
	balances, err := warehouseBalances(tx, *warehouse)
	if err != nil {
		return err
	}
	items := []core.ChildRecord{}
	for _, product := range products {
		item := child.Row()
		for _, row := range count.Children[0] {
			if uuidOf(row.Get(child, "productId")) == product {
				item = row
				break
			}
		}
		item.Set(child, "productId", product)
		item.Set(child, "expectedQuantity", expectedOf(balances, product))
		items = append(items, item)
	}
	count.Children[0] = items
	count.Set("status", "counting")
	count.Set("startedAt", tx.Now)
	return a.Finish(d.app, c)
}

type countLine struct {
	ProductID       *uuid.UUID       `json:"productId"`
	CountedQuantity *decimal.Decimal `json:"countedQuantity"`
}

type counts struct {
	Items *[]*countLine `json:"items"`
}

func (k *counts) check() error {
	var errs core.Errors
	if k.Items == nil || len(*k.Items) == 0 {
		errs.Add("items", "não deve estar vazio")
	}
	if k.Items != nil {
		for i, line := range *k.Items {
			path := fmt.Sprintf("items[%d]", i)
			if line == nil {
				errs.Add(path, "não deve ser nulo")
				continue
			}
			if line.ProductID == nil {
				errs.Add(path+".productId", "não deve ser nulo")
			}
			core.Check(&errs, path+".countedQuantity", orNil(line.CountedQuantity),
				[]core.Rule{core.NotNull, core.DecimalMin("0", true)})
		}
	}
	return errs.Check()
}

// countItems records the counts; a product out of the snapshot (found on the shelf) joins the
// count with its current balance
func (d documents) countItems(c fiber.Ctx) error {
	// The body is checked first, before the action
	if _, err := d.app.Authenticate(c); err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var k counts
	if err := body.Parse("counts", &k); err != nil {
		return err
	}
	if err := k.check(); err != nil {
		return err
	}
	a, err := core.BeginAction(d.app, c, &Inventory, inventoryGuard)
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "counting" {
		return core.InvalidStatus(status, "contar")
	}
	count, tx := a.Record, a.Tx
	child := &Inventory.Children[0]
	warehouse := uuidOf(count.Get("warehouseId"))
	// The expected quantities of the products added to the count, read once
	var balances map[uuid.UUID]decimal.Decimal
	for i, line := range *k.Items {
		product := *line.ProductID
		position := -1
		for n, row := range count.Children[0] {
			if uuidOf(row.Get(child, "productId")) == product {
				position = n
				break
			}
		}
		if position < 0 {
			field := fmt.Sprintf("items[%d].productId", i)
			found, err := Product(tx, product)
			if err != nil {
				return err
			}
			if found == nil {
				return core.Invalid(field, "Produto não encontrado.")
			}
			if !found.ControlsStock {
				return core.Invalid(field, found.SKU+" não controla estoque.")
			}
			if balances == nil {
				if balances, err = warehouseBalances(tx, warehouse); err != nil {
					return err
				}
			}
			item := child.Row()
			id := core.NewID()
			item.ID = &id
			item.Set(child, "productId", product)
			item.Set(child, "expectedQuantity", expectedOf(balances, product))
			count.Children[0] = append(count.Children[0], item)
			position = len(count.Children[0]) - 1
		}
		item := &count.Children[0][position]
		item.Set(child, "countedQuantity", *line.CountedQuantity)
		item.Set(child, "countedBy", a.Caller.UserID)
		item.Set(child, "countedAt", tx.Now)
	}
	return a.Finish(d.app, c)
}

// close adjusts the differences: counting -> closed; items not counted are left as they are
func (d documents) close(c fiber.Ctx) error {
	a, err := core.BeginAction(d.app, c, &Inventory, inventoryGuard)
	if err != nil {
		return err
	}
	defer a.Tx.Close()
	if status := a.Status(); status != "counting" {
		return core.InvalidStatus(status, "fechar")
	}
	count, tx := a.Record, a.Tx
	child := &Inventory.Children[0]
	var ins, outs []Line
	for _, row := range count.Children[0] {
		counted, expected := decimalPtr(row.Get(child, "countedQuantity")), decimalPtr(row.Get(child, "expectedQuantity"))
		if counted == nil || expected == nil {
			continue
		}
		difference := counted.Sub(*expected)
		if difference.IsZero() {
			continue
		}
		abs := difference.Abs()
		line := NewLine(uuidOf(row.Get(child, "productId")), &abs)
		if difference.IsPositive() {
			ins = append(ins, line)
		} else {
			outs = append(outs, line)
		}
	}
	source := SourceOf("inventory", "inventory_count", count.Id())
	warehouse := uuidOf(count.Get("warehouseId"))
	// Pre-lock all affected balances in product_id order, then apply Out before In so product
	// locks (in updateAverageCosts) are only acquired after every stock_balance lock is held.
	allProducts := make([]uuid.UUID, 0, len(ins)+len(outs))
	for _, l := range ins {
		allProducts = append(allProducts, l.Product)
	}
	for _, l := range outs {
		allProducts = append(allProducts, l.Product)
	}
	if _, err := LockBalances(tx, allProducts, warehouse); err != nil {
		return err
	}
	// The count is the truth: it may take the balance below zero
	if _, err := MoveLines(tx, warehouse, Out, source, outs, true); err != nil {
		return err
	}
	if _, err := MoveLines(tx, warehouse, In, source, ins, true); err != nil {
		return err
	}
	count.Set("status", "closed")
	count.Set("closedAt", tx.Now)
	return a.Finish(d.app, c)
}

func inventoryRoutes(app *core.App, g *core.Router) {
	d := documents{app: app}
	g.POST("/:id/start", d.start)
	g.PUT("/:id/items", d.countItems)
	g.POST("/:id/close", d.close)
	g.POST("/:id/cancel", d.cancel(&Inventory, inventoryGuard, "open", "counting"))
	core.Routes(app, g, &Inventory)
}
