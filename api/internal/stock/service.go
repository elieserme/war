// Package stock is the stock of the company (04 §6): balances, movements, manual adjustments,
// transfers between warehouses and inventory counts.
//
// The service is the only way the stock changes (04 §11.2): each line becomes a
// stock_movement and updates the stock_balance of the product in the warehouse, locked
// (select ... for update) until the commit of the caller's transaction, so concurrent
// documents never oversell. Entries recompute the weighted average cost; exits take the
// current one and keep it. Products that do not control stock (services) make no movement.
package stock

import (
	"fmt"
	"slices"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// NegativeAllowed is the company's allowNegativeStock (02 §11, 04 §11.2): an exit larger than
// the available quantity goes through, leaving the balance negative
func NegativeAllowed(tx *core.Tx) (bool, error) {
	settings, err := core.LoadCompanySettings(tx.Ctx(), tx, tx.Tenant)
	return settings.AllowNegativeStock, err
}

const (
	In  = "in"
	Out = "out"
)

// Line is a product and quantity; UnitCost only for entries (nil = the current average cost)
type Line struct {
	Product  uuid.UUID
	Quantity *decimal.Decimal
	UnitCost *decimal.Decimal
	Notes    *string
	// Of a product tracked by lot or serial: which lots, adding to the quantity
	Lots []LotQty
}

func NewLine(product uuid.UUID, quantity *decimal.Decimal) Line {
	return Line{Product: product, Quantity: quantity}
}

// Source is what made the movements: the reason (sale, purchase, adjustment, transfer,
// inventory...), the document (its type and id) and, for a reversal, the movement undone.
// The kardex shows it, and a reversal finds the movements of a document by it.
type Source struct {
	Reason     string
	SourceType string
	SourceID   *uuid.UUID
	ReversalOf *uuid.UUID
	// The lines of tracked products may come without lots (a sale made offline, the return of
	// what left before the product was tracked): they move the product only
	LotsOptional bool
}

func SourceOf(reason, sourceType string, id uuid.UUID) Source {
	return Source{Reason: reason, SourceType: sourceType, SourceID: &id}
}

// Moved is a movement made: its id and the cost it took
type Moved struct {
	ID       uuid.UUID
	UnitCost decimal.Decimal
}

// ProductInfo is what the stock needs of a product
type ProductInfo struct {
	ID            uuid.UUID
	SKU           string
	Kind          string
	ControlsStock bool
	CostPrice     decimal.Decimal
	// none, serial or lot
	Tracking string
}

func (p *ProductInfo) Stocked() bool { return p.ControlsStock && p.Kind != "service" }

// Balance is the stock of a product in a warehouse (a stock_balance row). Quantity is what is
// physically there; Reserved is what confirmed sales hold before they are completed
// (Reserve); AverageCost is the weighted average cost of the units there.
type Balance struct {
	ID          uuid.UUID
	WarehouseID uuid.UUID
	Quantity    decimal.Decimal
	Reserved    decimal.Decimal
	AverageCost decimal.Decimal
}

// Available is what can still be sold or moved out: the quantity less the reserved
func (b *Balance) Available() decimal.Decimal { return b.Quantity.Sub(b.Reserved) }

// Scale is the value with exactly these decimal places, rounded half away from zero
// (setScale)
func Scale(value decimal.Decimal, places int32) decimal.Decimal { return value.Round(places) }

// Product is nil when there is no such product
func Product(tx *core.Tx, id uuid.UUID) (*ProductInfo, error) {
	products, err := Products(tx, []uuid.UUID{id})
	if err != nil {
		return nil, err
	}
	return products[id], nil
}

// Products are the products with these ids, by id; the ones that do not exist are absent
func Products(tx *core.Tx, ids []uuid.UUID) (map[uuid.UUID]*ProductInfo, error) {
	found := make(map[uuid.UUID]*ProductInfo, len(ids))
	if len(ids) == 0 {
		return found, nil
	}
	rows, err := tx.Query(tx.Ctx(), "select id, sku, kind, controls_stock, cost_price, tracking from product where tenant_id = $1 and id = any($2)",
		tx.Tenant, ids)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var p ProductInfo
		if err := rows.Scan(&p.ID, &p.SKU, &p.Kind, &p.ControlsStock, &p.CostPrice, &p.Tracking); err != nil {
			return nil, core.DBErr(err)
		}
		found[p.ID] = &p
	}
	return found, core.DBErr(rows.Err())
}

// RequireWarehouse is 422 on field unless the warehouse exists and is active
func RequireWarehouse(tx *core.Tx, id *uuid.UUID, field string) error {
	if id == nil {
		return core.Invalid(field, "Depósito não encontrado.")
	}
	var active bool
	err := tx.Row("select active from warehouse where tenant_id = $1 and id = $2", tx.Tenant, *id).Scan(&active)
	if core.IsNoRows(err) {
		return core.Invalid(field, "Depósito não encontrado.")
	}
	if err != nil {
		return core.DBErr(err)
	}
	if !active {
		return core.Invalid(field, "O depósito está inativo.")
	}
	return nil
}

// ResolveStoreWarehouse validates that record's storeId exists, fills warehouseId from the
// store's default warehouse when omitted, and verifies in one query that the warehouse is
// active, belongs to the store, and (when requireAllowSale is true) allows sales.
func ResolveStoreWarehouse(tx *core.Tx, record *core.Record, requireAllowSale bool, wrongStoreMsg string) error {
	store := record.UUIDPtr("storeId")
	if store == nil {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	var storeExists bool
	if err := tx.Row("select exists (select 1 from store where tenant_id = $1 and id = $2)", tx.Tenant, *store).Scan(&storeExists); err != nil {
		return core.DBErr(err)
	}
	if !storeExists {
		return core.Invalid("storeId", "Loja não encontrada.")
	}
	wid := record.UUIDPtr("warehouseId")
	if wid == nil {
		var id uuid.UUID
		err := tx.Row("select id from warehouse where tenant_id = $1 and store_id = $2 and is_default order by id limit 1", tx.Tenant, *store).Scan(&id)
		if core.IsNoRows(err) {
			return core.Invalid("warehouseId", "A loja não tem depósito padrão.")
		}
		if err != nil {
			return core.DBErr(err)
		}
		record.Set("warehouseId", id)
		wid = &id
	}
	var active, allowSale bool
	var ofStore uuid.UUID
	err := tx.Row("select active, store_id, allow_sale from warehouse where tenant_id = $1 and id = $2", tx.Tenant, *wid).
		Scan(&active, &ofStore, &allowSale)
	if core.IsNoRows(err) {
		return core.Invalid("warehouseId", "Depósito não encontrado.")
	}
	if err != nil {
		return core.DBErr(err)
	}
	if !active {
		return core.Invalid("warehouseId", "O depósito está inativo.")
	}
	if ofStore != *store {
		return core.Invalid("warehouseId", wrongStoreMsg)
	}
	if requireAllowSale && !allowSale {
		return core.Invalid("warehouseId", "O depósito não permite venda.")
	}
	return nil
}

// LockBalance is the balance row, created when missing and locked until the commit
func LockBalance(tx *core.Tx, product, warehouse uuid.UUID) (*Balance, error) {
	balances, err := LockBalances(tx, []uuid.UUID{product}, warehouse)
	if err != nil {
		return nil, err
	}
	return balances[product], nil
}

// BalanceKey identifies a stock_balance row across warehouses for deterministic locking.
type BalanceKey struct {
	Warehouse uuid.UUID
	Product   uuid.UUID
}

// LockBalanceKeys creates any missing balance rows and locks every requested (warehouse, product)
// pair in deterministic (warehouse_id, product_id) order so multi-warehouse operations never deadlock.
func LockBalanceKeys(tx *core.Tx, keys []BalanceKey) (map[BalanceKey]*Balance, error) {
	sorted := slices.Clone(keys)
	slices.SortFunc(sorted, func(a, b BalanceKey) int {
		if c := slices.Compare(a.Warehouse[:], b.Warehouse[:]); c != 0 {
			return c
		}
		return slices.Compare(a.Product[:], b.Product[:])
	})
	sorted = slices.Compact(sorted)
	balances := make(map[BalanceKey]*Balance, len(sorted))
	if len(sorted) == 0 {
		return balances, nil
	}
	fresh := make([]uuid.UUID, len(sorted))
	warehouses := make([]uuid.UUID, len(sorted))
	products := make([]uuid.UUID, len(sorted))
	for i, k := range sorted {
		fresh[i] = core.NewID()
		warehouses[i] = k.Warehouse
		products[i] = k.Product
	}
	if err := tx.X(`insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
		select $1, n.id, n.product_id, n.warehouse_id, 0, 0, 0, now()
		from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, product_id, warehouse_id, position)
		order by n.position
		on conflict (tenant_id, product_id, warehouse_id) do nothing`, tx.Tenant, fresh, products, warehouses); err != nil {
		return nil, err
	}
	rows, err := tx.Query(tx.Ctx(), `select b.id, b.product_id, b.warehouse_id, b.quantity, b.reserved_quantity, b.average_cost
		from stock_balance b
		join unnest($2::uuid[], $3::uuid[]) as k(warehouse_id, product_id)
		  on b.warehouse_id = k.warehouse_id and b.product_id = k.product_id
		where b.tenant_id = $1
		order by b.warehouse_id, b.product_id for update`, tx.Tenant, warehouses, products)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var b Balance
		var product uuid.UUID
		if err := rows.Scan(&b.ID, &product, &b.WarehouseID, &b.Quantity, &b.Reserved, &b.AverageCost); err != nil {
			return nil, core.DBErr(err)
		}
		balances[BalanceKey{Warehouse: b.WarehouseID, Product: product}] = &b
	}
	return balances, core.DBErr(rows.Err())
}

// RebalanceReservation locks the union of old and new stocked balances in deterministic
// (warehouse_id, product_id) order before releasing oldLines and reserving newLines.
func RebalanceReservation(tx *core.Tx, oldWarehouse uuid.UUID, oldLines []Line, newWarehouse uuid.UUID, newLines []Line) error {
	allIDs := make([]uuid.UUID, 0, len(oldLines)+len(newLines))
	for _, l := range oldLines {
		allIDs = append(allIDs, l.Product)
	}
	for _, l := range newLines {
		allIDs = append(allIDs, l.Product)
	}
	products, err := Products(tx, allIDs)
	if err != nil {
		return err
	}
	keys := make([]BalanceKey, 0, len(oldLines)+len(newLines))
	for _, l := range oldLines {
		if p := products[l.Product]; p != nil && p.Stocked() {
			keys = append(keys, BalanceKey{Warehouse: oldWarehouse, Product: l.Product})
		}
	}
	for _, l := range newLines {
		if p := products[l.Product]; p != nil && p.Stocked() {
			keys = append(keys, BalanceKey{Warehouse: newWarehouse, Product: l.Product})
		}
	}
	if _, err := LockBalanceKeys(tx, keys); err != nil {
		return err
	}
	if err := Release(tx, oldWarehouse, oldLines); err != nil {
		return err
	}
	return Reserve(tx, newWarehouse, newLines)
}

// LockBalances are the balances of the products in the warehouse, by product: the missing
// rows created, then all of them locked until the commit, in product order, so two
// documents never wait for each other (two statements, whatever the number of products)
func LockBalances(tx *core.Tx, products []uuid.UUID, warehouse uuid.UUID) (map[uuid.UUID]*Balance, error) {
	ids := slices.Clone(products)
	slices.SortFunc(ids, func(a, b uuid.UUID) int { return slices.Compare(a[:], b[:]) })
	ids = slices.Compact(ids)
	balances := make(map[uuid.UUID]*Balance, len(ids))
	if len(ids) == 0 {
		return balances, nil
	}
	fresh := make([]uuid.UUID, len(ids))
	for i := range fresh {
		fresh[i] = core.NewID()
	}
	if err := tx.X(`insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
		select $1, n.id, n.product_id, $2, 0, 0, 0, now() from unnest($3::uuid[], $4::uuid[]) with ordinality as n(id, product_id, position)
		order by n.position
		on conflict (tenant_id, product_id, warehouse_id) do nothing`, tx.Tenant, warehouse, fresh, ids); err != nil {
		return nil, err
	}
	// uuid sorts by its bytes in PostgreSQL too: the rows are locked in the order above
	rows, err := tx.Query(tx.Ctx(), `select id, product_id, warehouse_id, quantity, reserved_quantity, average_cost from stock_balance
		where tenant_id = $1 and warehouse_id = $2 and product_id = any($3) order by product_id for update`, tx.Tenant, warehouse, ids)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var b Balance
		var product uuid.UUID
		if err := rows.Scan(&b.ID, &product, &b.WarehouseID, &b.Quantity, &b.Reserved, &b.AverageCost); err != nil {
			return nil, core.DBErr(err)
		}
		balances[product] = &b
	}
	return balances, core.DBErr(rows.Err())
}

// Insufficient is the 409 of the lines without stock
func Insufficient(shortages map[string][]string) *core.Problem {
	p := core.Conflict("insufficient_stock", "Um ou mais itens não têm saldo disponível.")
	p.Title = "Estoque insuficiente"
	p.Errors = shortages
	return p
}

// shortage writes the quantities without trailing zeros (stripTrailingZeros)
func shortage(product *ProductInfo, balance *Balance, quantity decimal.Decimal) string {
	return fmt.Sprintf("%s: disponível %s, necessário %s.", product.SKU, balance.Available().String(), quantity.String())
}

// Locks are taken in product order, so two documents never wait for each other
func productOrder(lines []Line) []int {
	order := make([]int, len(lines))
	for i := range order {
		order[i] = i
	}
	slices.SortStableFunc(order, func(a, b int) int {
		return slices.Compare(lines[a].Product[:], lines[b].Product[:])
	})
	return order
}

func productsOf(lines []Line) []uuid.UUID {
	ids := make([]uuid.UUID, len(lines))
	for i, line := range lines {
		ids[i] = line.Product
	}
	return ids
}

// MoveLines moves the lines in or out of the warehouse. An exit larger than the available
// quantity is a 409 insufficient_stock listing every short line ("items[i]"), unless
// allowNegative (inventory and reversals of entries that were already used) or the company
// allows negative stock. Answers the
// movements made, in the order of the lines (nil for lines without stock control).
//
// The round trips do not grow with the lines: the products in one query, the balances
// created and locked in two, the movements and balances written in one batch, and the
// average cost of the products that got entries recomputed at the end.
func MoveLines(tx *core.Tx, warehouse uuid.UUID, direction string, source Source, lines []Line, allowNegative bool) ([]*Moved, error) {
	moved := make([]*Moved, len(lines))
	products, err := Products(tx, productsOf(lines))
	if err != nil {
		return nil, err
	}
	order := productOrder(lines)
	var stocked []uuid.UUID
	for _, i := range order {
		line := lines[i]
		product := products[line.Product]
		if product == nil {
			return nil, core.Invalid(fmt.Sprintf("items[%d].productId", i), "Produto não encontrado.")
		}
		if !product.Stocked() {
			continue
		}
		if line.Quantity == nil || !line.Quantity.IsPositive() {
			return nil, core.Invalid(fmt.Sprintf("items[%d].quantity", i), "A quantidade deve ser maior que zero.")
		}
		if product.Tracked() {
			if err := checkLots(product, *line.Quantity, line.Lots, !source.LotsOptional, fmt.Sprintf("items[%d].lots", i)); err != nil {
				return nil, err
			}
		}
		stocked = append(stocked, product.ID)
	}
	if direction == Out && !allowNegative && len(stocked) > 0 {
		if allowNegative, err = NegativeAllowed(tx); err != nil {
			return nil, err
		}
	}
	balances, err := LockBalances(tx, stocked, warehouse)
	if err != nil {
		return nil, err
	}
	shortages := map[string][]string{}
	batch := &pgx.Batch{}
	// The average cost the product falls back to: of its last entry
	entries := map[uuid.UUID]decimal.Decimal{}
	var work []lotWork
	for _, i := range order {
		line := lines[i]
		product := products[line.Product]
		if !product.Stocked() {
			continue
		}
		quantity := *line.Quantity
		balance := balances[product.ID]
		if direction == Out && !allowNegative && balance.Available().LessThan(quantity) {
			shortages[fmt.Sprintf("items[%d]", i)] = []string{shortage(product, balance, quantity)}
			continue
		}
		moved[i] = apply(tx, batch, product, balance, direction, source, line, quantity)
		if product.Tracked() && len(line.Lots) > 0 {
			work = append(work, lotWork{index: i, product: product, movement: moved[i].ID, lots: line.Lots})
		}
		if direction == In {
			entries[product.ID] = balance.AverageCost
		}
	}
	if len(shortages) > 0 {
		return nil, Insufficient(shortages)
	}
	// Each balance once, as it ended up after its lines
	for _, product := range slices.Compact(stocked) {
		balance := balances[product]
		batch.Queue("update stock_balance set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3 where tenant_id = $5 and id = $4",
			balance.Quantity, balance.AverageCost, tx.Now, balance.ID, tx.Tenant)
	}
	if err := tx.Send(batch); err != nil {
		return nil, err
	}
	if err := moveLots(tx, warehouse, direction, work, allowNegative); err != nil {
		return nil, err
	}
	if err := updateAverageCosts(tx, entries); err != nil {
		return nil, err
	}
	return moved, nil
}

// apply moves one line on its locked balance (in memory: MoveLines writes it once) and
// queues the movement (the kardex row).
//
// An entry changes the average cost by the weighted average of what was there and what
// comes in: 10 units at 5.00 and 30 more at 7.00 make 40 at (10*5 + 30*7) / 40 = 6.50. An
// exit takes the current average (6.50) as its cost and leaves the average as it was. The
// quantities keep 4 decimal places, the costs 4, the total of a movement 2.
func apply(tx *core.Tx, batch *pgx.Batch, product *ProductInfo, balance *Balance, direction string, source Source, line Line, quantity decimal.Decimal) *Moved {
	quantity = Scale(quantity, 4)
	var unitCost decimal.Decimal
	if direction == In {
		unitCost = balance.AverageCost
		if line.UnitCost != nil {
			unitCost = *line.UnitCost
		}
		unitCost = Scale(unitCost, 4)
		// Weighted average; a balance at or below zero starts over from the entry cost
		if !balance.Quantity.IsPositive() {
			balance.AverageCost = unitCost
		} else {
			total := balance.Quantity.Mul(balance.AverageCost).Add(quantity.Mul(unitCost))
			balance.AverageCost = total.DivRound(balance.Quantity.Add(quantity), 4)
		}
		balance.Quantity = balance.Quantity.Add(quantity)
	} else {
		unitCost = balance.AverageCost
		balance.Quantity = balance.Quantity.Sub(quantity)
	}
	// The id and occurred_at come after the lock of the balance: two documents that wait for
	// each other go into the history in the order they changed the balance, so the
	// balanceAfter of the kardex follow one another. created_at stays the time of the
	// transaction, as in the rest of the history.
	id := core.NewID()
	var notes any
	if line.Notes != nil {
		if n := trim(*line.Notes); n != "" {
			notes = n
		}
	}
	batch.Queue(`insert into stock_movement (tenant_id, id, created_at, created_by, product_id, warehouse_id, direction, reason,
			quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
			notes, occurred_at)
		values ($17, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, clock_timestamp())`,
		id, tx.Now, tx.Actor, product.ID, balance.WarehouseID, direction, source.Reason, quantity, unitCost,
		Scale(quantity.Mul(unitCost), 2), balance.Quantity, balance.AverageCost, source.SourceType, source.SourceID,
		source.ReversalOf, notes, tx.Tenant)
	return &Moved{ID: id, UnitCost: unitCost}
}

// product.average_cost: the average of the warehouses with stock, weighted by quantity (the
// fallback when none has stock), for each product that got entries
func updateAverageCosts(tx *core.Tx, fallbacks map[uuid.UUID]decimal.Decimal) error {
	if len(fallbacks) == 0 {
		return nil
	}
	ids := make([]uuid.UUID, 0, len(fallbacks))
	averages := make(map[uuid.UUID]decimal.Decimal, len(fallbacks))
	for id, fallback := range fallbacks {
		ids = append(ids, id)
		averages[id] = fallback
	}
	// Lock products in id order before reading cross-warehouse sums so concurrent warehouse
	// entries serialize on product and never overwrite each other's weighted average cost.
	existing, err := core.Records(tx.Ctx(), tx, &registers.Product, func(q *core.Query) {
		q.Push(" and id = any(").Bind(ids).Push(") order by id for update")
	})
	if err != nil {
		return err
	}
	rows, err := tx.Query(tx.Ctx(), `select product_id, sum(quantity * average_cost), sum(quantity) from stock_balance
		where tenant_id = $1 and product_id = any($2) and quantity > 0 group by product_id`, tx.Tenant, ids)
	if err != nil {
		return core.DBErr(err)
	}
	for rows.Next() {
		var id uuid.UUID
		var value, quantity decimal.NullDecimal
		if err := rows.Scan(&id, &value, &quantity); err != nil {
			rows.Close()
			return core.DBErr(err)
		}
		if value.Valid && quantity.Valid && !quantity.Decimal.IsZero() {
			averages[id] = value.Decimal.DivRound(quantity.Decimal, 4)
		}
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return core.DBErr(err)
	}
	changed := make([]*core.Record, len(existing))
	for i, record := range existing {
		changed[i] = record.Clone()
		changed[i].Set("averageCost", averages[record.Id()])
	}
	return core.WriteAll(tx, existing, changed)
}

// lockStocked are the products of the lines that control stock and their balances, locked
func lockStocked(tx *core.Tx, warehouse uuid.UUID, lines []Line) (map[uuid.UUID]*ProductInfo, map[uuid.UUID]*Balance, error) {
	products, err := Products(tx, productsOf(lines))
	if err != nil {
		return nil, nil, err
	}
	var stocked []uuid.UUID
	for id, product := range products {
		if product.Stocked() {
			stocked = append(stocked, id)
		} else {
			delete(products, id)
		}
	}
	balances, err := LockBalances(tx, stocked, warehouse)
	return products, balances, err
}

// Reserve reserves the lines for a confirmed sale (04 §11.3): the reserved quantity grows,
// and the available quantity must cover it (409 insufficient_stock, as MoveLines)
func Reserve(tx *core.Tx, warehouse uuid.UUID, lines []Line) error {
	products, balances, err := lockStocked(tx, warehouse, lines)
	if err != nil {
		return err
	}
	negative, err := NegativeAllowed(tx)
	if err != nil {
		return err
	}
	shortages := map[string][]string{}
	for _, i := range productOrder(lines) {
		line := lines[i]
		product := products[line.Product]
		if product == nil {
			continue
		}
		balance := balances[product.ID]
		quantity := decimal.Zero
		if line.Quantity != nil {
			quantity = *line.Quantity
		}
		if !negative && balance.Available().LessThan(quantity) {
			shortages[fmt.Sprintf("items[%d]", i)] = []string{shortage(product, balance, quantity)}
			continue
		}
		balance.Reserved = balance.Reserved.Add(quantity)
	}
	if len(shortages) > 0 {
		return Insufficient(shortages)
	}
	return setReserved(tx, balances)
}

// Release undoes Reserve (the sale was completed, changed or cancelled)
func Release(tx *core.Tx, warehouse uuid.UUID, lines []Line) error {
	products, balances, err := lockStocked(tx, warehouse, lines)
	if err != nil {
		return err
	}
	for _, i := range productOrder(lines) {
		line := lines[i]
		product := products[line.Product]
		if product == nil {
			continue
		}
		balance := balances[product.ID]
		quantity := decimal.Zero
		if line.Quantity != nil {
			quantity = *line.Quantity
		}
		balance.Reserved = decimal.Max(balance.Reserved.Sub(quantity), decimal.Zero)
	}
	return setReserved(tx, balances)
}

// setReserved writes the reserved quantity of the balances, in one round trip
func setReserved(tx *core.Tx, balances map[uuid.UUID]*Balance) error {
	batch := &pgx.Batch{}
	for _, balance := range balances {
		batch.Queue("update stock_balance set reserved_quantity = $1, updated_at = $2 where tenant_id = $4 and id = $3",
			balance.Reserved, tx.Now, balance.ID, tx.Tenant)
	}
	return tx.Send(batch)
}
