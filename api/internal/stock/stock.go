package stock

import (
	"context"
	"errors"
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// Balances, movements and manual adjustments of the stock (04 §6); every change goes through
// the service. Costs are null for whoever cannot see them (products.view_cost).

func trim(text string) string { return strings.TrimSpace(text) }

type BalanceFilter struct {
	Warehouse, Store, Category *uuid.UUID
	// Products: of any of them (productId repeated, the cards of a list in one call)
	Products          []uuid.UUID
	Q                 string
	BelowMin, NonZero bool
}

// maxProducts is how many productId a list of balances takes
const maxProducts = 100

type MovementFilter struct {
	Product, Warehouse, Source    *uuid.UUID
	Reason, Direction, SourceType string
	From, To                      *time.Time
	IDs                           []uuid.UUID
	filterIDs                     bool
}

func cost(value decimal.Decimal, places int32, withCost bool) any {
	if withCost {
		return core.Scaled(value, places)
	}
	return nil
}

const balancesFrom = " from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id" +
	" join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id"

func balanceWhere(q *core.Query, f *BalanceFilter) {
	q.Push(" where b.tenant_id = ").BindTenant()
	if f.Warehouse != nil {
		q.Push(" and b.warehouse_id = ").Bind(*f.Warehouse)
	}
	if f.Store != nil {
		q.Push(" and w.store_id = ").Bind(*f.Store)
	}
	if len(f.Products) > 0 {
		q.Push(" and b.product_id = any(").Bind(f.Products).Push(")")
	}
	if f.Category != nil {
		q.Push(" and p.category_id in ")
		registers.PushSubcategories(q, *f.Category)
	}
	if text := trim(f.Q); text != "" {
		q.Push(" and ")
		core.PushSearch(q, core.SearchPattern(text), "p.name", "p.sku", "p.barcode")
	}
	if f.BelowMin {
		q.Push(" and b.quantity < p.min_stock")
	}
	if f.NonZero {
		q.Push(" and b.quantity <> 0")
	}
}

// Paged is a page and size; nil for every row
type Paged struct{ Page, Size int64 }

func (p *Paged) push(q *core.Query) {
	if p != nil {
		q.Push(" limit ").Bind(p.Size).Push(" offset ").Bind(p.Page * p.Size)
	}
}

// Balances are the balances of the filter, by product name: the page and the total
func Balances(ctx context.Context, q core.Querier, f *BalanceFilter, page *Paged, withCost bool) ([]any, int64, error) {
	tenant, err := core.TenantOf(q)
	if err != nil {
		return nil, 0, err
	}
	count := core.NewQuery("select count(*)" + balancesFrom)
	count.Tenant = tenant
	balanceWhere(count, f)
	var total int64
	if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
		return nil, 0, core.DBErr(err)
	}
	sel := core.NewQuery(`select b.product_id, p.sku, p.name, b.warehouse_id, w.code, w.name, w.store_id, b.quantity,
		b.reserved_quantity, b.average_cost, p.min_stock, b.last_movement_at` + balancesFrom)
	sel.Tenant = tenant
	balanceWhere(sel, f)
	sel.Push(" order by p.name, w.code, b.id")
	page.push(sel)
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	defer rows.Close()
	items := []any{}
	for rows.Next() {
		var product, warehouse, store uuid.UUID
		var sku, name, code, warehouseName string
		var quantity, reserved, average, minStock decimal.Decimal
		var last *time.Time
		if err := rows.Scan(&product, &sku, &name, &warehouse, &code, &warehouseName, &store, &quantity, &reserved,
			&average, &minStock, &last); err != nil {
			return nil, 0, core.DBErr(err)
		}
		items = append(items, core.Obj("productId", product, "sku", sku, "name", name, "warehouseId", warehouse,
			"warehouseCode", code, "warehouseName", warehouseName, "storeId", store,
			"quantity", core.Scaled(quantity, 4), "reserved", core.Scaled(reserved, 4),
			"available", core.Scaled(quantity.Sub(reserved), 4), "averageCost", cost(average, 4, withCost),
			"minStock", core.Scaled(minStock, 4), "lastMovementAt", core.InstantPtr(last)))
	}
	if err := rows.Err(); err != nil {
		return nil, 0, core.DBErr(err)
	}
	return items, total, nil
}

const movementsFrom = " from stock_movement m join product p on p.tenant_id = m.tenant_id and p.id = m.product_id" +
	" join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id"

func movementWhere(q *core.Query, f *MovementFilter) {
	q.Push(" where m.tenant_id = ").BindTenant()
	if f.Product != nil {
		q.Push(" and m.product_id = ").Bind(*f.Product)
	}
	if f.Warehouse != nil {
		q.Push(" and m.warehouse_id = ").Bind(*f.Warehouse)
	}
	for _, c := range []struct{ column, value string }{
		{"m.reason", f.Reason}, {"m.direction", f.Direction}, {"m.source_type", f.SourceType}} {
		if c.value != "" {
			q.Push(" and " + c.column + " = ").Bind(c.value)
		}
	}
	if f.Source != nil {
		q.Push(" and m.source_id = ").Bind(*f.Source)
	}
	if f.From != nil {
		q.Push(" and m.occurred_at >= ").Bind(core.StartOfDay(*f.From))
	}
	if f.To != nil {
		q.Push(" and m.occurred_at < ").Bind(core.StartOfDay(f.To.AddDate(0, 0, 1)))
	}
	if f.filterIDs {
		q.Push(" and m.id = any(").Bind(f.IDs).Push(")")
	}
}

// Movements are the movements of the filter, newest first: the page and the total
func Movements(ctx context.Context, q core.Querier, f *MovementFilter, page *Paged, withCost bool) ([]any, int64, error) {
	tenant, err := core.TenantOf(q)
	if err != nil {
		return nil, 0, err
	}
	// Every filter is on the movement itself, and it always has its product and warehouse: the
	// total needs neither join
	count := core.NewQuery("select count(*) from stock_movement m")
	count.Tenant = tenant
	movementWhere(count, f)
	var total int64
	if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
		return nil, 0, core.DBErr(err)
	}
	sel := core.NewQuery(`select m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code, m.direction, m.reason,
		m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after, m.source_type, m.source_id,
		m.reversal_of, m.notes, m.occurred_at, m.created_by` + movementsFrom)
	sel.Tenant = tenant
	movementWhere(sel, f)
	sel.Push(" order by m.occurred_at desc, m.id desc")
	page.push(sel)
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	defer rows.Close()
	items := []any{}
	var ids []uuid.UUID
	for rows.Next() {
		var id, product, warehouse uuid.UUID
		var sku, name, code, direction, reason string
		var quantity, unitCost, totalCost, balanceAfter, averageAfter decimal.Decimal
		var sourceType, notes *string
		var source, reversal, createdBy *uuid.UUID
		var occurred time.Time
		if err := rows.Scan(&id, &product, &sku, &name, &warehouse, &code, &direction, &reason, &quantity, &unitCost,
			&totalCost, &balanceAfter, &averageAfter, &sourceType, &source, &reversal, &notes, &occurred,
			&createdBy); err != nil {
			return nil, 0, core.DBErr(err)
		}
		items = append(items, core.Obj("id", id, "productId", product, "sku", sku, "name", name,
			"warehouseId", warehouse, "warehouseCode", code, "direction", direction, "reason", reason,
			"quantity", core.Scaled(quantity, 4), "unitCost", cost(unitCost, 4, withCost),
			"totalCost", cost(totalCost, 2, withCost), "balanceAfter", core.Scaled(balanceAfter, 4),
			"averageCostAfter", cost(averageAfter, 4, withCost), "sourceType", sourceType, "sourceId", source,
			"reversalOf", reversal, "notes", notes, "occurredAt", core.Instant(occurred), "createdBy", createdBy))
		ids = append(ids, id)
	}
	if err := rows.Err(); err != nil {
		return nil, 0, core.DBErr(err)
	}
	rows.Close()
	lots, err := movementLotViews(ctx, q, tenant, ids)
	if err != nil {
		return nil, 0, err
	}
	for i, item := range items {
		list := lots[ids[i]]
		if list == nil {
			list = []any{}
		}
		item.(*core.Object).Set("lots", list)
	}
	return items, total, nil
}

type handlers struct{ app *core.App }

// views are the given movements, in the given order
func (h handlers) views(ctx context.Context, caller *core.Caller, ids []uuid.UUID) ([]any, error) {
	if len(ids) == 0 {
		return []any{}, nil
	}
	var items []any
	err := h.app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		var err error
		items, _, err = Movements(ctx, q, &MovementFilter{IDs: ids, filterIDs: true}, nil, caller.Can(registers.ViewCost))
		return err
	})
	if err != nil {
		return nil, err
	}
	ordered := []any{}
	for _, id := range ids {
		for _, item := range items {
			if v, _ := item.(*core.Object).Get("id"); v == id {
				ordered = append(ordered, item)
			}
		}
	}
	return ordered, nil
}

func text(o core.Origin, name string) string {
	v, _ := o.Param(name)
	if trim(v) == "" {
		return ""
	}
	return v
}

type uuidParams struct {
	o   core.Origin
	err error
}

func (u *uuidParams) get(name string) *uuid.UUID {
	if u.err != nil {
		return nil
	}
	id, err := u.o.UUIDParam(name)
	u.err = err
	return id
}

func (u *uuidParams) date(name string) *time.Time {
	if u.err != nil {
		return nil
	}
	d, err := u.o.DateParam(name)
	u.err = err
	return d
}

// productIDs are the productId of the query (repeatable, up to maxProducts); 400 for one that is not a UUID
func productIDs(o core.Origin) ([]uuid.UUID, error) {
	var ids []uuid.UUID
	for _, text := range o.Values("productId") {
		if trim(text) == "" {
			continue
		}
		id, ok := core.ParseUUID(trim(text))
		if !ok {
			return nil, core.BadRequest("Valor inválido no filtro 'productId'.")
		}
		ids = append(ids, id)
	}
	if len(ids) > maxProducts {
		return nil, core.BadRequest(fmt.Sprintf("No máximo %d valores no filtro 'productId'.", maxProducts))
	}
	return ids, nil
}

// listBalances is the balance of each product in each warehouse, by product name
func (h handlers) listBalances(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.app.Start(c, "stock.read")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	p := uuidParams{o: o}
	f := BalanceFilter{Warehouse: p.get("warehouseId"), Store: p.get("storeId"), Category: p.get("categoryId"),
		Q: text(o, "q"), BelowMin: o.Flag("belowMin"), NonZero: o.Flag("nonZero")}
	if p.err != nil {
		return p.err
	}
	if f.Products, err = productIDs(o); err != nil {
		return err
	}
	var items []any
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		items, total, err = Balances(ctx, q, &f, &Paged{page, size}, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

// listMovements is the stock movements, newest first
func (h handlers) listMovements(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, err := h.app.Start(c, "stock.read")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	p := uuidParams{o: o}
	f := MovementFilter{Product: p.get("productId"), Warehouse: p.get("warehouseId"), Reason: text(o, "reason"),
		Direction: text(o, "direction"), SourceType: text(o, "sourceType"), Source: p.get("sourceId"),
		From: p.date("dateFrom"), To: p.date("dateTo")}
	if p.err != nil {
		return p.err
	}
	var items []any
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		items, total, err = Movements(ctx, q, &f, &Paged{page, size}, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

func (h handlers) requireProduct(ctx context.Context, q core.Querier, id uuid.UUID) error {
	found, err := core.Exists(ctx, q, &registers.Product, id)
	if err != nil {
		return err
	}
	if !found {
		return core.NotFound()
	}
	return nil
}

// productStock is the balance of the product in each warehouse
func (h handlers) productStock(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "stock.read", "id")
	if err != nil {
		return err
	}
	var items []any
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := h.requireProduct(ctx, q, id); err != nil {
			return err
		}
		items, _, err = Balances(ctx, q, &BalanceFilter{Products: []uuid.UUID{id}}, nil, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, items)
}

// productMovements is the kardex: the movements of the product, newest first
func (h handlers) productMovements(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	id, err := core.PathID(c, "id")
	if err != nil {
		return err
	}
	if err := caller.Require("stock.read"); err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	p := uuidParams{o: o}
	f := MovementFilter{Product: &id, Warehouse: p.get("warehouseId"), Reason: text(o, "reason"),
		From: p.date("dateFrom"), To: p.date("dateTo")}
	if p.err != nil {
		return p.err
	}
	tenant, err := caller.Company()
	if err != nil {
		return err
	}
	var items []any
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := h.requireProduct(ctx, q, id); err != nil {
			return err
		}
		items, total, err = Movements(ctx, q, &f, &Paged{page, size}, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

type adjustmentItem struct {
	ProductID   *uuid.UUID       `json:"productId"`
	Direction   *string          `json:"direction"`
	Quantity    *decimal.Decimal `json:"quantity"`
	NewQuantity *decimal.Decimal `json:"newQuantity"`
	UnitCost    *decimal.Decimal `json:"unitCost"`
	Notes       *string          `json:"notes"`
	// Of a tracked product: [{code, quantity, expirationDate, manufacturingDate}]
	Lots any `json:"lots"`
}

type adjustment struct {
	WarehouseID *uuid.UUID         `json:"warehouseId"`
	Reason      *string            `json:"reason"`
	Items       *[]*adjustmentItem `json:"items"`
}

func orNil[T any](v *T) any {
	if v == nil {
		return nil
	}
	return *v
}

func (a *adjustment) check() error {
	var errs core.Errors
	if a.WarehouseID == nil {
		errs.Add("warehouseId", "não deve ser nulo")
	}
	core.Check(&errs, "reason", orNil(a.Reason), []core.Rule{core.NotNull, core.Pattern("adjustment|loss|internal_use|initial")})
	switch {
	case a.Items == nil || len(*a.Items) == 0:
		errs.Add("items", "não deve estar vazio")
	case len(*a.Items) > 500:
		errs.Add("items", "tamanho deve ser entre 0 e 500")
	}
	if a.Items != nil {
		atLeastZero := []core.Rule{core.DecimalMin("0", true)}
		for i, item := range *a.Items {
			path := fmt.Sprintf("items[%d]", i)
			if item == nil {
				errs.Add(path, "não deve ser nulo")
				continue
			}
			if item.ProductID == nil {
				errs.Add(path+".productId", "não deve ser nulo")
			}
			core.Check(&errs, path+".direction", orNil(item.Direction), []core.Rule{core.Pattern("in|out")})
			core.Check(&errs, path+".quantity", orNil(item.Quantity), []core.Rule{core.DecimalMin("0", false)})
			core.Check(&errs, path+".newQuantity", orNil(item.NewQuantity), atLeastZero)
			core.Check(&errs, path+".unitCost", orNil(item.UnitCost), atLeastZero)
			core.Check(&errs, path+".notes", orNil(item.Notes), []core.Rule{core.Max(5000)})
		}
	}
	return errs.Check()
}

// adjust is a manual adjustment: newQuantity moves the difference to the current balance;
// otherwise direction and quantity (loss and internal_use only go out, initial only in). The
// movements share the id of the adjustment as sourceId (sourceType manual).
func (h handlers) adjust(c fiber.Ctx) error {
	ctx := c.Context()
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return err
	}
	body, err := core.ReadBody(c)
	if err != nil {
		return err
	}
	var a adjustment
	if err := body.Parse("adjustment", &a); err != nil {
		return err
	}
	if err := a.check(); err != nil {
		return err
	}
	tenant, err := caller.Allow("stock.adjust")
	if err != nil {
		return err
	}
	id := core.NewID()
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	if err := RequireWarehouse(tx, a.WarehouseID, "warehouseId"); err != nil {
		return err
	}
	items := *a.Items
	order := make([]int, len(items))
	for i := range order {
		order[i] = i
	}
	slices.SortStableFunc(order, func(x, y int) int {
		return slices.Compare(items[x].ProductID[:], items[y].ProductID[:])
	})
	made := []uuid.UUID{}
	shortages := map[string][]string{}
	for _, i := range order {
		moved, err := adjustOne(tx, *a.Reason, *a.WarehouseID, items[i], i, id)
		var problem *core.Problem
		switch {
		case err == nil:
			if moved != nil {
				made = append(made, *moved)
			}
		case errors.As(err, &problem) && problem.Code == "insufficient_stock":
			for _, messages := range problem.Errors {
				shortages[fmt.Sprintf("items[%d]", i)] = messages
				break
			}
		default:
			return err
		}
	}
	if len(shortages) > 0 {
		return Insufficient(shortages)
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	movements, err := h.views(ctx, caller, made)
	if err != nil {
		return err
	}
	return core.JSONStatus(c, 201, core.Obj("id", id, "movements", movements))
}

func adjustOne(tx *core.Tx, reason string, warehouse uuid.UUID, item *adjustmentItem, index int, id uuid.UUID) (*uuid.UUID, error) {
	field := fmt.Sprintf("items[%d]", index)
	product, err := Product(tx, *item.ProductID)
	if err != nil {
		return nil, err
	}
	if product == nil {
		return nil, core.Invalid(field+".productId", "Produto não encontrado.")
	}
	if !product.ControlsStock {
		return nil, core.Invalid(field+".productId", product.SKU+" não controla estoque.")
	}
	direction := ""
	switch reason {
	case "loss", "internal_use":
		direction = Out
	case "initial":
		direction = In
	default:
		if item.Direction != nil {
			direction = *item.Direction
		}
	}
	if item.Direction != nil && direction != "" && *item.Direction != direction {
		return nil, core.Invalid(field+".direction", "Este motivo só permite "+direction+".")
	}
	quantity := item.Quantity
	if item.NewQuantity != nil {
		balance, err := LockBalance(tx, product.ID, warehouse)
		if err != nil {
			return nil, err
		}
		difference := item.NewQuantity.Sub(balance.Quantity)
		if difference.IsZero() {
			return nil, nil
		}
		byDifference := Out
		if difference.IsPositive() {
			byDifference = In
		}
		if direction != "" && direction != byDifference {
			return nil, core.Invalid(field+".newQuantity", "Este motivo só permite "+direction+".")
		}
		direction = byDifference
		abs := difference.Abs()
		quantity = &abs
	} else if direction == "" || quantity == nil {
		return nil, core.Invalid(field, "Informe newQuantity, ou direction e quantity.")
	}
	unitCost := item.UnitCost
	if unitCost == nil && direction == In {
		balance, err := LockBalance(tx, product.ID, warehouse)
		if err != nil {
			return nil, err
		}
		chosen := product.CostPrice
		if balance.AverageCost.IsPositive() {
			chosen = balance.AverageCost
		}
		unitCost = &chosen
	}
	lots, err := LotsOf(item.Lots, field+".lots")
	if err != nil {
		return nil, err
	}
	if !product.Tracked() && len(lots) > 0 {
		return nil, core.Invalid(field+".lots", product.SKU+" não é rastreado por lote ou série.")
	}
	line := Line{Product: product.ID, Quantity: quantity, UnitCost: unitCost, Notes: item.Notes, Lots: lots}
	moved, err := MoveLines(tx, warehouse, direction, SourceOf(reason, "manual", id), []Line{line}, false)
	if err != nil {
		return nil, err
	}
	if moved[0] == nil {
		return nil, nil
	}
	return &moved[0].ID, nil
}

// reverse reverses a manual movement with the opposite one (reason reversal), once
func (h handlers) reverse(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, id, err := h.app.StartWithID(c, "stock.adjust", "id")
	if err != nil {
		return err
	}
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return err
	}
	defer tx.Close()
	var product, warehouse uuid.UUID
	var direction, reason string
	var quantity, unitCost decimal.Decimal
	var sourceType *string
	var source *uuid.UUID
	err = tx.Row(`select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
		from stock_movement where tenant_id = $1 and id = $2 for update`, tx.Tenant, id).
		Scan(&product, &warehouse, &direction, &reason, &quantity, &unitCost, &sourceType, &source)
	if core.IsNoRows(err) {
		return core.NotFound()
	}
	if err != nil {
		return core.DBErr(err)
	}
	if sourceType == nil || *sourceType != "manual" || reason == "reversal" {
		return core.Conflict("not_reversible",
			"Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.")
	}
	var reversed bool
	if err := tx.Row("select exists (select 1 from stock_movement where tenant_id = $1 and reversal_of = $2)", tx.Tenant, id).Scan(&reversed); err != nil {
		return core.DBErr(err)
	}
	if reversed {
		return core.Conflict("already_reversed", "Este movimento já foi estornado.")
	}
	opposite := In
	if direction == In {
		opposite = Out
	}
	notes := "Estorno"
	lots, err := MovementLots(tx, []uuid.UUID{id})
	if err != nil {
		return err
	}
	line := Line{Product: product, Quantity: &quantity, UnitCost: &unitCost, Notes: &notes, Lots: lots[id]}
	moved, err := MoveLines(tx, warehouse, opposite, Source{Reason: "reversal", SourceType: "manual", SourceID: source,
		ReversalOf: &id, LotsOptional: true}, []Line{line}, false)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	var made []uuid.UUID
	if moved[0] != nil {
		made = append(made, moved[0].ID)
	}
	views, err := h.views(ctx, caller, made)
	if err != nil {
		return err
	}
	if len(views) == 0 {
		return core.NotFound()
	}
	return core.OK(c, views[len(views)-1])
}

// Routes mounts /v1/stock, the transfers, the inventory counts and the stock of a product
func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	g := e.Group("/v1/stock")
	g.GET("/balances", h.listBalances)
	g.GET("/movements", h.listMovements)
	g.POST("/adjustments", h.adjust)
	g.POST("/movements/:id/reverse", h.reverse)
	g.GET("/lots", h.listLots)
	g.GET("/lots/:id", h.getLot)
	g.GET("/lots/:id/trace", h.traceLot)
	transferRoutes(app, e.Group("/v1/stock/transfers"))
	inventoryRoutes(app, e.Group("/v1/inventory-counts"))
	e.GET("/v1/products/:id/stock", h.productStock)
	e.GET("/v1/products/:id/movements", h.productMovements)
}

// movementLotViews are the lots each movement moved ([{lotId, code, quantity}]), by movement
func movementLotViews(ctx context.Context, q core.Querier, tenant string, movements []uuid.UUID) (map[uuid.UUID][]any, error) {
	out := map[uuid.UUID][]any{}
	if len(movements) == 0 {
		return out, nil
	}
	rows, err := q.Query(ctx, `select ml.movement_id, ml.lot_id, l.code, ml.quantity from stock_movement_lot ml
		join stock_lot l on l.tenant_id = ml.tenant_id and l.id = ml.lot_id
		where ml.tenant_id = $1 and ml.movement_id = any($2) order by ml.movement_id, l.code`, tenant, movements)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var movement, lot uuid.UUID
		var code string
		var quantity decimal.Decimal
		if err := rows.Scan(&movement, &lot, &code, &quantity); err != nil {
			return nil, core.DBErr(err)
		}
		out[movement] = append(out[movement], core.Obj("lotId", lot, "code", code, "quantity", core.Scaled(quantity, 4)))
	}
	return out, core.DBErr(rows.Err())
}
