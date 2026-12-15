package stock

// Tracking of the stock by lot or serial number (04 §6.3). A product with tracking lot or
// serial moves its stock by lots: each line of a document says which lots (or serial numbers)
// and how much of each, and every movement keeps them (stock_movement_lot). The balance of each
// lot in each warehouse (stock_lot_balance) is where the lot is; the movements of a lot, with
// the documents that made them, are its path from the purchase to the customer.
//
// A serial is a lot of one unit: quantity 1, and only in one place at a time.

import (
	"fmt"
	"slices"
	"strings"
	"time"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

const (
	TrackingNone   = "none"
	TrackingSerial = "serial"
	TrackingLot    = "lot"
)

// LotQty is a lot (or serial number) of a line and its quantity; the dates only on entries
type LotQty struct {
	Code          string
	Quantity      decimal.Decimal
	Expiration    *time.Time
	Manufacturing *time.Time
}

// maxLots is how many lots a line takes
const maxLots = 500

func field(o any, key string) (any, bool) {
	switch t := o.(type) {
	case map[string]any:
		v, ok := t[key]
		return v, ok
	case *core.Object:
		return t.Get(key)
	}
	return nil, false
}

func dateOf(v any, path string) (*time.Time, error) {
	if v == nil {
		return nil, nil
	}
	text, ok := v.(string)
	if !ok {
		return nil, core.Invalid(path, "Informe uma data (aaaa-mm-dd).")
	}
	if strings.TrimSpace(text) == "" {
		return nil, nil
	}
	d, ok := core.ParseDate(strings.TrimSpace(text))
	if !ok {
		return nil, core.Invalid(path, "Informe uma data (aaaa-mm-dd).")
	}
	return &d, nil
}

// LotsOf reads the lots of a line (the JSON of the item, [{code, quantity, expirationDate,
// manufacturingDate}]): 422 on path for one that is not well formed. A blank quantity is 1
// (a serial number). Repeated codes are added together.
func LotsOf(value any, path string) ([]LotQty, error) {
	if j, ok := value.(core.JSON); ok {
		value = j.V
	}
	if value == nil {
		return nil, nil
	}
	list, ok := value.([]any)
	if !ok {
		return nil, core.Invalid(path, "Informe uma lista de lotes ou séries.")
	}
	if len(list) > maxLots {
		return nil, core.Invalid(path, fmt.Sprintf("No máximo %d lotes ou séries por item.", maxLots))
	}
	var lots []LotQty
	index := map[string]int{}
	for i, each := range list {
		at := fmt.Sprintf("%s[%d]", path, i)
		raw, _ := field(each, "code")
		code, _ := raw.(string)
		code = strings.TrimSpace(code)
		if code == "" {
			return nil, core.Invalid(at+".code", "Informe o lote ou o número de série.")
		}
		if len([]rune(code)) > 60 {
			return nil, core.Invalid(at+".code", "O lote ou a série tem no máximo 60 caracteres.")
		}
		quantity := decimal.NewFromInt(1)
		if q, present := field(each, "quantity"); present && q != nil {
			d, ok := core.ParseDecimal(q)
			if !ok || !d.IsPositive() {
				return nil, core.Invalid(at+".quantity", "A quantidade deve ser maior que zero.")
			}
			quantity = Scale(d, 4)
		}
		expiration, _ := field(each, "expirationDate")
		exp, err := dateOf(expiration, at+".expirationDate")
		if err != nil {
			return nil, err
		}
		manufacturing, _ := field(each, "manufacturingDate")
		man, err := dateOf(manufacturing, at+".manufacturingDate")
		if err != nil {
			return nil, err
		}
		if exp != nil && man != nil && exp.Before(*man) {
			return nil, core.Invalid(at+".expirationDate", "A validade deve ser depois da fabricação.")
		}
		if j, seen := index[code]; seen {
			lots[j].Quantity = lots[j].Quantity.Add(quantity)
			if lots[j].Expiration == nil {
				lots[j].Expiration = exp
			}
			if lots[j].Manufacturing == nil {
				lots[j].Manufacturing = man
			}
			continue
		}
		index[code] = len(lots)
		lots = append(lots, LotQty{Code: code, Quantity: quantity, Expiration: exp, Manufacturing: man})
	}
	return lots, nil
}

// LotsJSON is the JSON kept in the item: the lots as LotsOf read them
func LotsJSON(lots []LotQty) core.JSON {
	out := []any{}
	for _, l := range lots {
		var exp, man any
		if l.Expiration != nil {
			exp = core.FormatDate(*l.Expiration)
		}
		if l.Manufacturing != nil {
			man = core.FormatDate(*l.Manufacturing)
		}
		out = append(out, core.Obj("code", l.Code, "quantity", core.Scaled(l.Quantity, 4),
			"expirationDate", exp, "manufacturingDate", man))
	}
	return core.JSON{V: out}
}

// sumOf is the quantity of the lots
func sumOf(lots []LotQty) decimal.Decimal {
	total := decimal.Zero
	for _, l := range lots {
		total = total.Add(l.Quantity)
	}
	return total
}

// checkLots is 422 on path unless the lots fit the product and the quantity: none for a
// product without tracking; for a tracked one, lots that add to the quantity (when required
// or given), whole units for a serial number
func checkLots(product *ProductInfo, quantity decimal.Decimal, lots []LotQty, required bool, path string) error {
	if !product.Tracked() {
		if len(lots) > 0 {
			return core.Invalid(path, product.SKU+" não é rastreado por lote ou série.")
		}
		return nil
	}
	if len(lots) == 0 {
		if required {
			return core.Invalid(path, fmt.Sprintf("%s é rastreado: informe %s.", product.SKU, product.lotNoun(true)))
		}
		return nil
	}
	if product.Tracking == TrackingSerial {
		for i, l := range lots {
			if !l.Quantity.Equal(decimal.NewFromInt(1)) {
				return core.Invalid(fmt.Sprintf("%s[%d].quantity", path, i), "Cada número de série é uma unidade.")
			}
		}
	}
	if total := sumOf(lots); !Scale(total, 4).Equal(Scale(quantity, 4)) {
		return core.Invalid(path, fmt.Sprintf("%s: %s somam %s, a quantidade do item é %s.", product.SKU,
			product.lotNoun(true), total.String(), Scale(quantity, 4).String()))
	}
	return nil
}

func (p *ProductInfo) Tracked() bool {
	return p.Stocked() && (p.Tracking == TrackingLot || p.Tracking == TrackingSerial)
}

func (p *ProductInfo) lotNoun(plural bool) string {
	switch {
	case p.Tracking == TrackingSerial && plural:
		return "os números de série"
	case p.Tracking == TrackingSerial:
		return "o número de série"
	case plural:
		return "os lotes"
	}
	return "o lote"
}

// CheckItemLots reads, checks and normalizes the lots of the items of a document (the JSON
// field lots of the child): 422 for lots of a product without tracking, of a serial that is
// not one unit, or that do not add to the quantity of the item. Lots may still be missing
// while the document is a draft: required says whether they must be there now.
func CheckItemLots(tx *core.Tx, record *core.Record, childIndex int, required bool, skip func(row *core.ChildRecord) bool) error {
	child := &record.Spec.Children[childIndex]
	rows := record.Children[childIndex]
	ids := make([]uuid.UUID, 0, len(rows))
	for _, row := range rows {
		if id := core.UUIDPtr(row.Get(child, "productId")); id != nil {
			ids = append(ids, *id)
		}
	}
	products, err := Products(tx, ids)
	if err != nil {
		return err
	}
	for i := range rows {
		row := &rows[i]
		path := fmt.Sprintf("%s[%d].lots", child.Name, i)
		lots, err := LotsOf(row.Get(child, "lots"), path)
		if err != nil {
			return err
		}
		row.Set(child, "lots", LotsJSON(lots))
		if skip != nil && skip(row) {
			continue
		}
		id := core.UUIDPtr(row.Get(child, "productId"))
		if id == nil || products[*id] == nil {
			continue
		}
		if err := checkLots(products[*id], core.DecimalOrZero(row.Get(child, "quantity")), lots, required, path); err != nil {
			return err
		}
	}
	return nil
}

// ItemLots are the lots of an item row, as CheckItemLots kept them
func ItemLots(child *core.Child, row *core.ChildRecord) []LotQty {
	lots, _ := LotsOf(row.Get(child, "lots"), "lots")
	return lots
}

type lotRow struct {
	id         uuid.UUID
	product    uuid.UUID
	kind, code string
	expiration *time.Time
}

type lotKey struct {
	product uuid.UUID
	code    string
}

// lotWork is what a line of MoveLines does to the lots: the movement and its lots
type lotWork struct {
	index    int
	product  *ProductInfo
	movement uuid.UUID
	lots     []LotQty
}

// moveLots moves the lots of the lines made by MoveLines: the lots created on their first
// entry (the dates of an entry fill the ones the lot does not have yet), their balances in the
// warehouse created and locked in lot order, an exit checked against the balance of each lot,
// a serial number that enters checked against being in stock somewhere already, and the lots
// of each movement kept
func moveLots(tx *core.Tx, warehouse uuid.UUID, direction string, work []lotWork, allowNegative bool) error {
	if len(work) == 0 {
		return nil
	}
	var products []uuid.UUID
	var codes []string
	for _, w := range work {
		for _, l := range w.lots {
			products = append(products, w.product.ID)
			codes = append(codes, l.Code)
		}
	}
	found, err := findLots(tx, products, codes)
	if err != nil {
		return err
	}
	// The lots still missing: created by an entry (or by an exit that may go below zero)
	batch := &pgx.Batch{}
	for _, w := range work {
		for i, l := range w.lots {
			key := lotKey{w.product.ID, l.Code}
			lot, ok := found[key]
			path := fmt.Sprintf("items[%d].lots[%d]", w.index, i)
			if !ok {
				if direction == Out && !allowNegative {
					return core.Invalid(path+".code", fmt.Sprintf("%s: %s %s não existe.", w.product.SKU, nounOf(w.product.Tracking), l.Code))
				}
				lot = &lotRow{id: core.NewID(), product: w.product.ID, kind: w.product.Tracking, code: l.Code, expiration: l.Expiration}
				found[key] = lot
				batch.Queue(`insert into stock_lot (tenant_id, id, product_id, kind, code, expiration_date, manufacturing_date,
						created_at, created_by, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $8)`,
					tx.Tenant, lot.id, w.product.ID, lot.kind, l.Code, l.Expiration, l.Manufacturing, tx.Now, tx.Actor)
				continue
			}
			if direction != In || (l.Expiration == nil && l.Manufacturing == nil) {
				continue
			}
			if l.Expiration != nil && lot.expiration != nil && !lot.expiration.Equal(*l.Expiration) {
				return core.Invalid(path+".expirationDate", fmt.Sprintf("O lote %s já tem a validade %s.", l.Code,
					lot.expiration.Format("02/01/2006")))
			}
			if l.Expiration != nil && lot.expiration == nil {
				lot.expiration = l.Expiration
			}
			batch.Queue(`update stock_lot set expiration_date = coalesce(expiration_date, $3),
					manufacturing_date = coalesce(manufacturing_date, $4), updated_at = $5
				where tenant_id = $1 and id = $2`, tx.Tenant, lot.id, l.Expiration, l.Manufacturing, tx.Now)
		}
	}
	if batch.Len() > 0 {
		if err := tx.Send(batch); err != nil {
			return err
		}
	}
	ids := make([]uuid.UUID, 0, len(found))
	for _, w := range work {
		for _, l := range w.lots {
			ids = append(ids, found[lotKey{w.product.ID, l.Code}].id)
		}
	}
	balances, err := lockLotBalances(tx, warehouse, ids, found)
	if err != nil {
		return err
	}
	// A serial number that enters is nowhere else: the sum of its balances, those of the other
	// warehouses too (this one is locked above)
	inStock := map[uuid.UUID]bool{}
	if direction == In {
		var serials []uuid.UUID
		for _, w := range work {
			if w.product.Tracking == TrackingSerial {
				for _, l := range w.lots {
					serials = append(serials, found[lotKey{w.product.ID, l.Code}].id)
				}
			}
		}
		if len(serials) > 0 {
			rows, err := tx.Query(tx.Ctx(), `select lot_id from stock_lot_balance where tenant_id = $1 and lot_id = any($2)
				group by lot_id having sum(quantity) > 0`, tx.Tenant, serials)
			if err != nil {
				return core.DBErr(err)
			}
			for rows.Next() {
				var id uuid.UUID
				if err := rows.Scan(&id); err != nil {
					rows.Close()
					return core.DBErr(err)
				}
				inStock[id] = true
			}
			rows.Close()
			if err := rows.Err(); err != nil {
				return core.DBErr(err)
			}
		}
	}
	shortages := map[string][]string{}
	batch = &pgx.Batch{}
	for _, w := range work {
		for i, l := range w.lots {
			lot := found[lotKey{w.product.ID, l.Code}]
			b := balances[lot.id]
			path := fmt.Sprintf("items[%d].lots[%d]", w.index, i)
			if direction == In {
				if w.product.Tracking == TrackingSerial && (inStock[lot.id] || b.quantity.IsPositive()) {
					return core.Invalid(path+".code", fmt.Sprintf("%s: o número de série %s já está no estoque.", w.product.SKU, l.Code))
				}
				b.quantity = b.quantity.Add(l.Quantity)
			} else {
				if !allowNegative && b.quantity.LessThan(l.Quantity) {
					shortages[path] = []string{fmt.Sprintf("%s, %s %s: disponível %s, necessário %s.", w.product.SKU,
						nounOf(w.product.Tracking), l.Code, b.quantity.String(), l.Quantity.String())}
					continue
				}
				b.quantity = b.quantity.Sub(l.Quantity)
			}
			batch.Queue(`insert into stock_movement_lot (tenant_id, id, movement_id, lot_id, quantity) values ($1, $2, $3, $4, $5)`,
				tx.Tenant, core.NewID(), w.movement, lot.id, l.Quantity)
		}
	}
	if len(shortages) > 0 {
		return Insufficient(shortages)
	}
	for _, b := range balances {
		batch.Queue("update stock_lot_balance set quantity = $3, updated_at = $4 where tenant_id = $1 and id = $2",
			tx.Tenant, b.id, b.quantity, tx.Now)
	}
	return tx.Send(batch)
}

func nounOf(tracking string) string {
	if tracking == TrackingSerial {
		return "a série"
	}
	return "o lote"
}

// findLots are the lots of these (product, code) pairs that exist, by pair
func findLots(tx *core.Tx, products []uuid.UUID, codes []string) (map[lotKey]*lotRow, error) {
	found := map[lotKey]*lotRow{}
	if len(products) == 0 {
		return found, nil
	}
	rows, err := tx.Query(tx.Ctx(), `select l.id, l.product_id, l.kind, l.code, l.expiration_date from stock_lot l
		join unnest($2::uuid[], $3::text[]) as k(product_id, code) on l.product_id = k.product_id and l.code = k.code
		where l.tenant_id = $1`, tx.Tenant, products, codes)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var l lotRow
		if err := rows.Scan(&l.id, &l.product, &l.kind, &l.code, &l.expiration); err != nil {
			return nil, core.DBErr(err)
		}
		found[lotKey{l.product, l.code}] = &l
	}
	return found, core.DBErr(rows.Err())
}

type lotBalance struct {
	id       uuid.UUID
	quantity decimal.Decimal
}

// lockLotBalances are the balances of the lots in the warehouse, by lot: created when missing,
// then locked in lot order
func lockLotBalances(tx *core.Tx, warehouse uuid.UUID, lots []uuid.UUID, found map[lotKey]*lotRow) (map[uuid.UUID]*lotBalance, error) {
	ids := slices.Clone(lots)
	slices.SortFunc(ids, func(a, b uuid.UUID) int { return slices.Compare(a[:], b[:]) })
	ids = slices.Compact(ids)
	productOf := map[uuid.UUID]uuid.UUID{}
	for _, l := range found {
		productOf[l.id] = l.product
	}
	fresh := make([]uuid.UUID, len(ids))
	products := make([]uuid.UUID, len(ids))
	for i, id := range ids {
		fresh[i] = core.NewID()
		products[i] = productOf[id]
	}
	if err := tx.X(`insert into stock_lot_balance (tenant_id, id, lot_id, product_id, warehouse_id, quantity, updated_at)
		select $1, n.id, n.lot_id, n.product_id, $2, 0, now()
		from unnest($3::uuid[], $4::uuid[], $5::uuid[]) with ordinality as n(id, lot_id, product_id, position)
		order by n.position
		on conflict (tenant_id, lot_id, warehouse_id) do nothing`, tx.Tenant, warehouse, fresh, ids, products); err != nil {
		return nil, err
	}
	rows, err := tx.Query(tx.Ctx(), `select id, lot_id, quantity from stock_lot_balance
		where tenant_id = $1 and warehouse_id = $2 and lot_id = any($3) order by lot_id for update`, tx.Tenant, warehouse, ids)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	balances := make(map[uuid.UUID]*lotBalance, len(ids))
	for rows.Next() {
		var b lotBalance
		var lot uuid.UUID
		if err := rows.Scan(&b.id, &lot, &b.quantity); err != nil {
			return nil, core.DBErr(err)
		}
		balances[lot] = &b
	}
	return balances, core.DBErr(rows.Err())
}

// MovementLots are the lots each of these movements moved, by movement (to undo them with
// the same lots)
func MovementLots(tx *core.Tx, movements []uuid.UUID) (map[uuid.UUID][]LotQty, error) {
	out := map[uuid.UUID][]LotQty{}
	if len(movements) == 0 {
		return out, nil
	}
	rows, err := tx.Query(tx.Ctx(), `select ml.movement_id, l.code, ml.quantity from stock_movement_lot ml
		join stock_lot l on l.tenant_id = ml.tenant_id and l.id = ml.lot_id
		where ml.tenant_id = $1 and ml.movement_id = any($2) order by ml.movement_id, l.code`, tx.Tenant, movements)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var movement uuid.UUID
		var l LotQty
		if err := rows.Scan(&movement, &l.Code, &l.Quantity); err != nil {
			return nil, core.DBErr(err)
		}
		out[movement] = append(out[movement], l)
	}
	return out, core.DBErr(rows.Err())
}
