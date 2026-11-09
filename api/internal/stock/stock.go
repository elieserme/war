package stock

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strings"
	"time"

	"github.com/danielgtaylor/huma/v2"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// Balances, movements and manual adjustments of the stock (04 §6); every change goes through
// the service. Costs are null for whoever cannot see them (products.view_cost).

func trim(text string) string { return strings.TrimSpace(text) }

type BalanceFilter struct {
	Warehouse, Store, Product, Category *uuid.UUID
	Q                                   string
	BelowMin, NonZero                   bool
}

type MovementFilter struct {
	Product, Warehouse, Source    *uuid.UUID
	Reason, Direction, SourceType string
	From, To                      *time.Time
	IDs                           []uuid.UUID
	filterIDs                     bool
}

func cost(value decimal.Decimal, places int32, withCost bool) *string {
	if withCost {
		text := core.Scaled(value, places)
		return &text
	}
	return nil
}

// BalanceView is the balance of a product in a warehouse
type BalanceView struct {
	ProductID      uuid.UUID `json:"productId"`
	SKU            string    `json:"sku"`
	Name           string    `json:"name"`
	WarehouseID    uuid.UUID `json:"warehouseId"`
	WarehouseCode  string    `json:"warehouseCode"`
	WarehouseName  string    `json:"warehouseName"`
	StoreID        uuid.UUID `json:"storeId"`
	Quantity       string    `json:"quantity" doc:"Com 4 casas"`
	Reserved       string    `json:"reserved" doc:"Reservado por pedidos confirmados"`
	Available      string    `json:"available" doc:"quantity - reserved"`
	AverageCost    *string   `json:"averageCost" doc:"Nulo sem products.view_cost"`
	MinStock       string    `json:"minStock"`
	LastMovementAt *string   `json:"lastMovementAt" format:"date-time"`
}

const balancesFrom = " from stock_balance b join product p on p.id = b.product_id join warehouse w on w.id = b.warehouse_id where true"

func balanceWhere(q *core.Query, f *BalanceFilter) {
	if f.Warehouse != nil {
		q.Push(" and b.warehouse_id = ").Bind(*f.Warehouse)
	}
	if f.Store != nil {
		q.Push(" and w.store_id = ").Bind(*f.Store)
	}
	if f.Product != nil {
		q.Push(" and b.product_id = ").Bind(*f.Product)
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

// Balances are the balances of the filter, by product name: the page (every row without
// one) and the total
func Balances(ctx context.Context, q core.Querier, f *BalanceFilter, page *core.PageParams, withCost bool) ([]BalanceView, int64, error) {
	count := core.NewQuery("select count(*)" + balancesFrom)
	balanceWhere(count, f)
	var total int64
	if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
		return nil, 0, core.DBErr(err)
	}
	sel := core.NewQuery(`select b.product_id, p.sku, p.name, b.warehouse_id, w.code, w.name, w.store_id, b.quantity,
		b.reserved_quantity, b.average_cost, p.min_stock, b.last_movement_at` + balancesFrom)
	balanceWhere(sel, f)
	sel.Push(" order by p.name, w.code, b.id")
	if page != nil {
		page.Window(sel)
	}
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	defer rows.Close()
	items := []BalanceView{}
	for rows.Next() {
		var b BalanceView
		var quantity, reserved, average, minStock decimal.Decimal
		var last *time.Time
		if err := rows.Scan(&b.ProductID, &b.SKU, &b.Name, &b.WarehouseID, &b.WarehouseCode, &b.WarehouseName,
			&b.StoreID, &quantity, &reserved, &average, &minStock, &last); err != nil {
			return nil, 0, core.DBErr(err)
		}
		b.Quantity, b.Reserved = core.Scaled(quantity, 4), core.Scaled(reserved, 4)
		b.Available, b.AverageCost = core.Scaled(quantity.Sub(reserved), 4), cost(average, 4, withCost)
		b.MinStock = core.Scaled(minStock, 4)
		if last != nil {
			at := core.Instant(*last)
			b.LastMovementAt = &at
		}
		items = append(items, b)
	}
	if err := rows.Err(); err != nil {
		return nil, 0, core.DBErr(err)
	}
	return items, total, nil
}

// MovementView is a movement of the stock
type MovementView struct {
	ID               uuid.UUID  `json:"id"`
	ProductID        uuid.UUID  `json:"productId"`
	SKU              string     `json:"sku"`
	Name             string     `json:"name"`
	WarehouseID      uuid.UUID  `json:"warehouseId"`
	WarehouseCode    string     `json:"warehouseCode"`
	Direction        string     `json:"direction" enum:"in,out"`
	Reason           string     `json:"reason"`
	Quantity         string     `json:"quantity" doc:"Com 4 casas"`
	UnitCost         *string    `json:"unitCost" doc:"Nulo sem products.view_cost"`
	TotalCost        *string    `json:"totalCost" doc:"Nulo sem products.view_cost"`
	BalanceAfter     string     `json:"balanceAfter"`
	AverageCostAfter *string    `json:"averageCostAfter" doc:"Nulo sem products.view_cost"`
	SourceType       *string    `json:"sourceType"`
	SourceID         *uuid.UUID `json:"sourceId" nullable:"true"`
	ReversalOf       *uuid.UUID `json:"reversalOf" nullable:"true"`
	Notes            *string    `json:"notes"`
	OccurredAt       string     `json:"occurredAt" format:"date-time"`
	CreatedBy        *uuid.UUID `json:"createdBy" nullable:"true"`
}

const movementsFrom = " from stock_movement m join product p on p.id = m.product_id join warehouse w on w.id = m.warehouse_id where true"

func movementWhere(q *core.Query, f *MovementFilter) {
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

// Movements are the movements of the filter, newest first: the page (every row without one)
// and the total
func Movements(ctx context.Context, q core.Querier, f *MovementFilter, page *core.PageParams, withCost bool) ([]MovementView, int64, error) {
	count := core.NewQuery("select count(*)" + movementsFrom)
	movementWhere(count, f)
	var total int64
	if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
		return nil, 0, core.DBErr(err)
	}
	sel := core.NewQuery(`select m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code, m.direction, m.reason,
		m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after, m.source_type, m.source_id,
		m.reversal_of, m.notes, m.occurred_at, m.created_by` + movementsFrom)
	movementWhere(sel, f)
	sel.Push(" order by m.occurred_at desc, m.id desc")
	if page != nil {
		page.Window(sel)
	}
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	defer rows.Close()
	items := []MovementView{}
	for rows.Next() {
		var m MovementView
		var quantity, unitCost, totalCost, balanceAfter, averageAfter decimal.Decimal
		var occurred time.Time
		if err := rows.Scan(&m.ID, &m.ProductID, &m.SKU, &m.Name, &m.WarehouseID, &m.WarehouseCode, &m.Direction,
			&m.Reason, &quantity, &unitCost, &totalCost, &balanceAfter, &averageAfter, &m.SourceType, &m.SourceID,
			&m.ReversalOf, &m.Notes, &occurred, &m.CreatedBy); err != nil {
			return nil, 0, core.DBErr(err)
		}
		m.Quantity, m.UnitCost = core.Scaled(quantity, 4), cost(unitCost, 4, withCost)
		m.TotalCost, m.BalanceAfter = cost(totalCost, 2, withCost), core.Scaled(balanceAfter, 4)
		m.AverageCostAfter, m.OccurredAt = cost(averageAfter, 4, withCost), core.Instant(occurred)
		items = append(items, m)
	}
	if err := rows.Err(); err != nil {
		return nil, 0, core.DBErr(err)
	}
	return items, total, nil
}

type handlers struct{ app *core.App }

// views are the given movements, in the given order
func (h handlers) views(ctx context.Context, caller *core.Caller, ids []uuid.UUID) ([]MovementView, error) {
	if len(ids) == 0 {
		return []MovementView{}, nil
	}
	var items []MovementView
	err := h.app.DB.Read(ctx, caller.CompanyID, func(q core.Querier) error {
		var err error
		items, _, err = Movements(ctx, q, &MovementFilter{IDs: ids, filterIDs: true}, nil, caller.Can(registers.ViewCost))
		return err
	})
	if err != nil {
		return nil, err
	}
	ordered := []MovementView{}
	for _, id := range ids {
		for _, item := range items {
			if item.ID == id {
				ordered = append(ordered, item)
			}
		}
	}
	return ordered, nil
}

type balancesInput struct {
	core.PageParams
	WarehouseID string `query:"warehouseId" format:"uuid"`
	StoreID     string `query:"storeId" format:"uuid"`
	ProductID   string `query:"productId" format:"uuid"`
	CategoryID  string `query:"categoryId" format:"uuid" doc:"A categoria e as de baixo"`
	Q           string `query:"q" doc:"Busca no nome, no SKU e no código de barras"`
	BelowMin    bool   `query:"belowMin" doc:"Só abaixo do estoque mínimo"`
	NonZero     bool   `query:"nonZero" doc:"Só os saldos diferentes de zero"`
}

// listBalances is the balance of each product in each warehouse, by product name
func (h handlers) listBalances(ctx context.Context, in *balancesInput) (*core.PageOf[BalanceView], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	f := BalanceFilter{Warehouse: core.QueryUUID(in.WarehouseID), Store: core.QueryUUID(in.StoreID),
		Product: core.QueryUUID(in.ProductID), Category: core.QueryUUID(in.CategoryID), Q: in.Q,
		BelowMin: in.BelowMin, NonZero: in.NonZero}
	var items []BalanceView
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		items, total, err = Balances(ctx, q, &f, &in.PageParams, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return nil, err
	}
	return core.NewPage(ctx, in.PageParams, items, total), nil
}

// ProductMovementFilter is the filters of the movements of a product
type ProductMovementFilter struct {
	WarehouseID string `query:"warehouseId" format:"uuid"`
	Reason      string `query:"reason" doc:"O motivo (sale, purchase, adjustment, transfer_out, ...)"`
	DateFrom    string `query:"dateFrom" format:"date"`
	DateTo      string `query:"dateTo" format:"date"`
}

type movementsInput struct {
	core.PageParams
	ProductMovementFilter
	ProductID  string `query:"productId" format:"uuid"`
	Direction  string `query:"direction" enum:"in,out"`
	SourceType string `query:"sourceType" doc:"O tipo do documento (sales_order, purchase_receipt, manual, ...)"`
	SourceID   string `query:"sourceId" format:"uuid"`
}

// listMovements is the stock movements, newest first
func (h handlers) listMovements(ctx context.Context, in *movementsInput) (*core.PageOf[MovementView], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	f := MovementFilter{Product: core.QueryUUID(in.ProductID), Warehouse: core.QueryUUID(in.WarehouseID),
		Reason: in.Reason, Direction: in.Direction, SourceType: in.SourceType, Source: core.QueryUUID(in.SourceID),
		From: core.QueryDate(in.DateFrom), To: core.QueryDate(in.DateTo)}
	var items []MovementView
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		items, total, err = Movements(ctx, q, &f, &in.PageParams, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return nil, err
	}
	return core.NewPage(ctx, in.PageParams, items, total), nil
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
func (h handlers) productStock(ctx context.Context, in *core.ID) (*core.Out[[]BalanceView], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	var items []BalanceView
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := h.requireProduct(ctx, q, in.ID); err != nil {
			return err
		}
		items, _, err = Balances(ctx, q, &BalanceFilter{Product: &in.ID}, nil, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return nil, err
	}
	return core.Typed(items), nil
}

type productMovementsInput struct {
	core.ID
	core.PageParams
	ProductMovementFilter
}

// productMovements is the kardex: the movements of the product, newest first
func (h handlers) productMovements(ctx context.Context, in *productMovementsInput) (*core.PageOf[MovementView], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	id := in.ID.ID
	f := MovementFilter{Product: &id, Warehouse: core.QueryUUID(in.WarehouseID), Reason: in.Reason,
		From: core.QueryDate(in.DateFrom), To: core.QueryDate(in.DateTo)}
	var items []MovementView
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if err := h.requireProduct(ctx, q, id); err != nil {
			return err
		}
		items, total, err = Movements(ctx, q, &f, &in.PageParams, caller.Can(registers.ViewCost))
		return err
	}); err != nil {
		return nil, err
	}
	return core.NewPage(ctx, in.PageParams, items, total), nil
}

type adjustmentItem struct {
	ProductID   uuid.UUID        `json:"productId"`
	Direction   *string          `json:"direction,omitempty" nullable:"true" enum:"in,out" doc:"Com quantity; loss e internal_use só saem, initial só entra"`
	Quantity    *decimal.Decimal `json:"quantity,omitempty" nullable:"true" doc:"Com direction: a quantidade, maior que 0"`
	NewQuantity *decimal.Decimal `json:"newQuantity,omitempty" nullable:"true" doc:"O saldo novo: move a diferença para o saldo atual"`
	UnitCost    *decimal.Decimal `json:"unitCost,omitempty" nullable:"true" doc:"De uma entrada; o custo médio (ou o de compra) quando não dado"`
	Notes       *string          `json:"notes,omitempty" nullable:"true" maxLength:"5000"`
}

type adjustInput struct {
	Body struct {
		WarehouseID uuid.UUID        `json:"warehouseId"`
		Reason      string           `json:"reason" enum:"adjustment,loss,internal_use,initial"`
		Notes       *string          `json:"notes,omitempty" nullable:"true" maxLength:"5000" doc:"A observação dos itens que não têm a sua"`
		Items       []adjustmentItem `json:"items" minItems:"1" maxItems:"500"`
	}
}

// Adjustment is the movements of an adjustment, which share its id as their sourceId
type Adjustment struct {
	ID        uuid.UUID      `json:"id"`
	Movements []MovementView `json:"movements"`
}

func orNil[T any](v *T) any {
	if v == nil {
		return nil
	}
	return *v
}

// adjust is a manual adjustment: newQuantity moves the difference to the current balance;
// otherwise direction and quantity (loss and internal_use only go out, initial only in). The
// movements share the id of the adjustment as sourceId (sourceType manual).
func (h handlers) adjust(ctx context.Context, in *adjustInput) (*core.Out[Adjustment], error) {
	a := in.Body
	var errs core.Errors
	atLeastZero := []core.Rule{core.DecimalMin("0", true)}
	for i, item := range a.Items {
		path := fmt.Sprintf("items[%d]", i)
		core.Check(&errs, path+".quantity", orNil(item.Quantity), []core.Rule{core.DecimalMin("0", false)})
		core.Check(&errs, path+".newQuantity", orNil(item.NewQuantity), atLeastZero)
		core.Check(&errs, path+".unitCost", orNil(item.UnitCost), atLeastZero)
	}
	if err := errs.Check(); err != nil {
		return nil, err
	}
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	id := core.NewID()
	tx, err := core.Begin(ctx, h.app, tenant, caller.UserID)
	if err != nil {
		return nil, err
	}
	defer tx.Close()
	if err := RequireWarehouse(tx, &a.WarehouseID, "warehouseId"); err != nil {
		return nil, err
	}
	items := a.Items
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
		if items[i].Notes == nil {
			items[i].Notes = a.Notes
		}
		moved, err := adjustOne(tx, a.Reason, a.WarehouseID, &items[i], i, id)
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
			return nil, err
		}
	}
	if len(shortages) > 0 {
		return nil, Insufficient(shortages)
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	movements, err := h.views(ctx, caller, made)
	if err != nil {
		return nil, err
	}
	return core.Typed(Adjustment{ID: id, Movements: movements}), nil
}

func adjustOne(tx *core.Tx, reason string, warehouse uuid.UUID, item *adjustmentItem, index int, id uuid.UUID) (*uuid.UUID, error) {
	field := fmt.Sprintf("items[%d]", index)
	product, err := Product(tx, item.ProductID)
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
	line := Line{Product: product.ID, Quantity: quantity, UnitCost: unitCost, Notes: item.Notes}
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
func (h handlers) reverse(ctx context.Context, in *core.ID) (*core.Out[MovementView], error) {
	id := in.ID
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
	var product, warehouse uuid.UUID
	var direction, reason string
	var quantity, unitCost decimal.Decimal
	var sourceType *string
	var source *uuid.UUID
	err = tx.Row(`select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
		from stock_movement where id = $1`, id).
		Scan(&product, &warehouse, &direction, &reason, &quantity, &unitCost, &sourceType, &source)
	if core.IsNoRows(err) {
		return nil, core.NotFound()
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	if sourceType == nil || *sourceType != "manual" || reason == "reversal" {
		return nil, core.Conflict("not_reversible",
			"Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.")
	}
	var reversed bool
	if err := tx.Row("select exists (select 1 from stock_movement where reversal_of = $1)", id).Scan(&reversed); err != nil {
		return nil, core.DBErr(err)
	}
	if reversed {
		return nil, core.Conflict("already_reversed", "Este movimento já foi estornado.")
	}
	opposite := In
	if direction == In {
		opposite = Out
	}
	notes := "Estorno"
	line := Line{Product: product, Quantity: &quantity, UnitCost: &unitCost, Notes: &notes}
	moved, err := MoveLines(tx, warehouse, opposite, Source{Reason: "reversal", SourceType: "manual", SourceID: source,
		ReversalOf: &id}, []Line{line}, false)
	if err != nil {
		return nil, err
	}
	if err := tx.Commit(); err != nil {
		return nil, err
	}
	var made []uuid.UUID
	if moved[0] != nil {
		made = append(made, moved[0].ID)
	}
	views, err := h.views(ctx, caller, made)
	if err != nil {
		return nil, err
	}
	if len(views) == 0 {
		return nil, core.NotFound()
	}
	return core.Typed(views[len(views)-1]), nil
}

// Routes mounts /v1/stock, the transfers, the inventory counts and the stock of a product
func Routes(app *core.App, api huma.API) {
	h := handlers{app: app}
	read := core.Auth("stock.read")
	huma.Register(api, core.Op(http.MethodGet, "/v1/stock/balances", "list-stock-balances", "Stock",
		"O saldo de cada produto em cada depósito, por nome", read), h.listBalances)
	huma.Register(api, core.Op(http.MethodGet, "/v1/stock/movements", "list-stock-movements", "Stock",
		"Os movimentos, dos mais novos", read), h.listMovements)
	huma.Register(api, core.Op(http.MethodPost, "/v1/stock/adjustments", "create-stock-adjustments", "Stock",
		"Ajuste manual: newQuantity, ou direction e quantity, por item", core.Auth("stock.adjust"),
		core.Answers(http.StatusConflict), func(op *huma.Operation) { op.DefaultStatus = http.StatusCreated }), h.adjust)
	huma.Register(api, core.Op(http.MethodPost, "/v1/stock/movements/{id}/reverse", "reverse-stock-movements", "Stock",
		"Estorna um movimento manual com o oposto, uma vez", core.Auth("stock.adjust"),
		core.Answers(http.StatusNotFound, http.StatusConflict)), h.reverse)
	transferRoutes(app, api)
	inventoryRoutes(app, api)
	huma.Register(api, core.Op(http.MethodGet, "/v1/products/{id}/stock", "stock-products", "Products",
		"O saldo do produto em cada depósito", read, core.Answers(http.StatusNotFound)), h.productStock)
	huma.Register(api, core.Op(http.MethodGet, "/v1/products/{id}/movements", "movements-products", "Products",
		"O kardex: os movimentos do produto, dos mais novos", read, core.Answers(http.StatusNotFound)), h.productMovements)
}
