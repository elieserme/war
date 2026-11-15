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
	"github.com/shopspring/decimal"

	"decisao/internal/core"
	"decisao/internal/registers"
)

// Until the company settings exist (02 §11), negative stock is never allowed
const AllowNegativeStock = false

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
	var p ProductInfo
	err := tx.Row("select id, sku, kind, controls_stock, cost_price from product where tenant_id = $1 and id = $2", tx.Tenant, id).
		Scan(&p.ID, &p.SKU, &p.Kind, &p.ControlsStock, &p.CostPrice)
	if core.IsNoRows(err) {
		return nil, nil
	}
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &p, nil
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

// LockBalance is the balance row, created when missing and locked until the commit
func LockBalance(tx *core.Tx, product, warehouse uuid.UUID) (*Balance, error) {
	if err := tx.X(`insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
		values ($4, $1, $2, $3, 0, 0, 0, now()) on conflict (tenant_id, product_id, warehouse_id) do nothing`,
		core.NewID(), product, warehouse, tx.Tenant); err != nil {
		return nil, err
	}
	var b Balance
	err := tx.Row(`select id, warehouse_id, quantity, reserved_quantity, average_cost from stock_balance
		where tenant_id = $3 and product_id = $1 and warehouse_id = $2 for update`, product, warehouse, tx.Tenant).
		Scan(&b.ID, &b.WarehouseID, &b.Quantity, &b.Reserved, &b.AverageCost)
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &b, nil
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

// MoveLines moves the lines in or out of the warehouse. An exit larger than the available
// quantity is a 409 insufficient_stock listing every short line ("items[i]"), unless
// allowNegative (inventory and reversals of entries that were already used). Answers the
// movements made, in the order of the lines (nil for lines without stock control).
func MoveLines(tx *core.Tx, warehouse uuid.UUID, direction string, source Source, lines []Line, allowNegative bool) ([]*Moved, error) {
	moved := make([]*Moved, len(lines))
	shortages := map[string][]string{}
	for _, i := range productOrder(lines) {
		line := lines[i]
		product, err := Product(tx, line.Product)
		if err != nil {
			return nil, err
		}
		if product == nil {
			return nil, core.Invalid(fmt.Sprintf("items[%d].productId", i), "Produto não encontrado.")
		}
		if !product.Stocked() {
			continue
		}
		if line.Quantity == nil || !line.Quantity.IsPositive() {
			return nil, core.Invalid(fmt.Sprintf("items[%d].quantity", i), "A quantidade deve ser maior que zero.")
		}
		quantity := *line.Quantity
		balance, err := LockBalance(tx, product.ID, warehouse)
		if err != nil {
			return nil, err
		}
		if direction == Out && !(allowNegative || AllowNegativeStock) && balance.Available().LessThan(quantity) {
			shortages[fmt.Sprintf("items[%d]", i)] = []string{shortage(product, balance, quantity)}
			continue
		}
		if moved[i], err = apply(tx, product, balance, direction, source, line, quantity); err != nil {
			return nil, err
		}
	}
	if len(shortages) > 0 {
		return nil, Insufficient(shortages)
	}
	return moved, nil
}

// apply moves one line on its locked balance and writes the movement (the kardex row).
//
// An entry changes the average cost by the weighted average of what was there and what
// comes in: 10 units at 5.00 and 30 more at 7.00 make 40 at (10*5 + 30*7) / 40 = 6.50. An
// exit takes the current average (6.50) as its cost and leaves the average as it was. The
// quantities keep 4 decimal places, the costs 4, the total of a movement 2.
func apply(tx *core.Tx, product *ProductInfo, balance *Balance, direction string, source Source, line Line, quantity decimal.Decimal) (*Moved, error) {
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
	if err := tx.X("update stock_balance set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3 where tenant_id = $5 and id = $4",
		balance.Quantity, balance.AverageCost, tx.Now, balance.ID, tx.Tenant); err != nil {
		return nil, err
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
	if err := tx.X(`insert into stock_movement (tenant_id, id, created_at, created_by, product_id, warehouse_id, direction, reason,
			quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
			notes, occurred_at)
		values ($17, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, clock_timestamp())`,
		id, tx.Now, tx.Actor, product.ID, balance.WarehouseID, direction, source.Reason, quantity, unitCost,
		Scale(quantity.Mul(unitCost), 2), balance.Quantity, balance.AverageCost, source.SourceType, source.SourceID,
		source.ReversalOf, notes, tx.Tenant); err != nil {
		return nil, err
	}
	if direction == In {
		if err := updateAverageCost(tx, product.ID, balance.AverageCost); err != nil {
			return nil, err
		}
	}
	return &Moved{ID: id, UnitCost: unitCost}, nil
}

// product.average_cost: the average of the warehouses with stock, weighted by quantity
func updateAverageCost(tx *core.Tx, product uuid.UUID, fallback decimal.Decimal) error {
	var value, quantity decimal.NullDecimal
	if err := tx.Row("select sum(quantity * average_cost), sum(quantity) from stock_balance where tenant_id = $2 and product_id = $1 and quantity > 0",
		product, tx.Tenant).Scan(&value, &quantity); err != nil {
		return core.DBErr(err)
	}
	average := fallback
	if value.Valid && quantity.Valid && !quantity.Decimal.IsZero() {
		average = value.Decimal.DivRound(quantity.Decimal, 4)
	}
	// Through the record, so the product keeps its history
	existing, err := core.Find(tx.Ctx(), tx, &registers.Product, product, true)
	if err != nil || existing == nil {
		return err
	}
	changed := existing.Clone()
	changed.Set("averageCost", average)
	return core.Write(tx, existing, changed)
}

// Reserve reserves the lines for a confirmed sale (04 §11.3): the reserved quantity grows,
// and the available quantity must cover it (409 insufficient_stock, as MoveLines)
func Reserve(tx *core.Tx, warehouse uuid.UUID, lines []Line) error {
	shortages := map[string][]string{}
	for _, i := range productOrder(lines) {
		line := lines[i]
		product, err := Product(tx, line.Product)
		if err != nil {
			return err
		}
		if product == nil || !product.Stocked() {
			continue
		}
		balance, err := LockBalance(tx, product.ID, warehouse)
		if err != nil {
			return err
		}
		quantity := decimal.Zero
		if line.Quantity != nil {
			quantity = *line.Quantity
		}
		if !AllowNegativeStock && balance.Available().LessThan(quantity) {
			shortages[fmt.Sprintf("items[%d]", i)] = []string{shortage(product, balance, quantity)}
			continue
		}
		if err := setReserved(tx, balance, balance.Reserved.Add(quantity)); err != nil {
			return err
		}
	}
	if len(shortages) > 0 {
		return Insufficient(shortages)
	}
	return nil
}

// Release undoes Reserve (the sale was completed, changed or cancelled)
func Release(tx *core.Tx, warehouse uuid.UUID, lines []Line) error {
	for _, i := range productOrder(lines) {
		line := lines[i]
		product, err := Product(tx, line.Product)
		if err != nil {
			return err
		}
		if product == nil || !product.Stocked() {
			continue
		}
		balance, err := LockBalance(tx, product.ID, warehouse)
		if err != nil {
			return err
		}
		quantity := decimal.Zero
		if line.Quantity != nil {
			quantity = *line.Quantity
		}
		if err := setReserved(tx, balance, decimal.Max(balance.Reserved.Sub(quantity), decimal.Zero)); err != nil {
			return err
		}
	}
	return nil
}

func setReserved(tx *core.Tx, balance *Balance, reserved decimal.Decimal) error {
	return tx.X("update stock_balance set reserved_quantity = $1, updated_at = $2 where tenant_id = $4 and id = $3", reserved, tx.Now, balance.ID, tx.Tenant)
}
