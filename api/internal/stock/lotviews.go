package stock

// Where the lots and serial numbers are, and the path of each one (04 §6.3): GET
// /v1/stock/lots finds them (by the code, the product, the warehouse, the expiration), with
// the balance in each warehouse; GET /v1/stock/lots/{id}/trace is the lot with every movement
// it was in, oldest first, each with its document and the supplier or the customer of it:
// from the purchase to the customer.

import (
	"context"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

type LotFilter struct {
	Product, Warehouse, Store *uuid.UUID
	Q, Code, Kind             string
	// With a positive balance (in the warehouse or store of the filter, when given)
	InStock bool
	// Expiring until the day (the expired included)
	ExpiresBefore *time.Time
	IDs           []uuid.UUID
}

const lotsFrom = " from stock_lot l join product p on p.tenant_id = l.tenant_id and p.id = l.product_id"

// lotBalanceScope is the balances of the lot the filter counts: of the warehouse or store
func lotBalanceScope(q *core.Query, f *LotFilter) {
	q.Push("from stock_lot_balance lb join warehouse w on w.tenant_id = lb.tenant_id and w.id = lb.warehouse_id" +
		" where lb.tenant_id = l.tenant_id and lb.lot_id = l.id")
	if f.Warehouse != nil {
		q.Push(" and lb.warehouse_id = ").Bind(*f.Warehouse)
	}
	if f.Store != nil {
		q.Push(" and w.store_id = ").Bind(*f.Store)
	}
}

func lotWhere(q *core.Query, f *LotFilter) {
	q.Push(" where l.tenant_id = ").BindTenant()
	if f.Product != nil {
		q.Push(" and l.product_id = ").Bind(*f.Product)
	}
	if f.Kind != "" {
		q.Push(" and l.kind = ").Bind(f.Kind)
	}
	if code := trim(f.Code); code != "" {
		q.Push(" and l.code = ").Bind(code)
	}
	if text := trim(f.Q); text != "" {
		q.Push(" and ")
		core.PushSearch(q, core.SearchPattern(text), "l.code", "p.name", "p.sku", "p.barcode")
	}
	if f.ExpiresBefore != nil {
		q.Push(" and l.expiration_date <= ").Bind(core.FormatDate(*f.ExpiresBefore)).Push("::date")
	}
	if len(f.IDs) > 0 {
		q.Push(" and l.id = any(").Bind(f.IDs).Push(")")
	}
	if f.InStock || f.Warehouse != nil || f.Store != nil {
		q.Push(" and exists (select 1 ")
		lotBalanceScope(q, f)
		if f.InStock {
			q.Push(" and lb.quantity > 0")
		} else {
			q.Push(" and lb.quantity <> 0")
		}
		q.Push(")")
	}
}

// Lots are the lots of the filter, the first to expire first (FEFO), each with its balances
func Lots(ctx context.Context, q core.Querier, f *LotFilter, page *Paged) ([]any, int64, error) {
	tenant, err := core.TenantOf(q)
	if err != nil {
		return nil, 0, err
	}
	count := core.NewQuery("select count(*)" + lotsFrom)
	count.Tenant = tenant
	lotWhere(count, f)
	var total int64
	if err := q.QueryRow(ctx, count.SQL(), count.Args...).Scan(&total); err != nil {
		return nil, 0, core.DBErr(err)
	}
	sel := core.NewQuery(`select l.id, l.product_id, p.sku, p.name, p.location, l.kind, l.code, l.expiration_date,
		l.manufacturing_date, l.created_at` + lotsFrom)
	sel.Tenant = tenant
	lotWhere(sel, f)
	sel.Push(" order by l.expiration_date nulls last, p.name, l.code, l.id")
	page.push(sel)
	rows, err := q.Query(ctx, sel.SQL(), sel.Args...)
	if err != nil {
		return nil, 0, core.DBErr(err)
	}
	type lot struct {
		id, product               uuid.UUID
		sku, name, kind, code     string
		location                  *string
		expiration, manufacturing *time.Time
		created                   time.Time
	}
	var lots []lot
	for rows.Next() {
		var l lot
		if err := rows.Scan(&l.id, &l.product, &l.sku, &l.name, &l.location, &l.kind, &l.code, &l.expiration,
			&l.manufacturing, &l.created); err != nil {
			rows.Close()
			return nil, 0, core.DBErr(err)
		}
		lots = append(lots, l)
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, 0, core.DBErr(err)
	}
	ids := make([]uuid.UUID, len(lots))
	for i, l := range lots {
		ids[i] = l.id
	}
	balances, err := lotBalances(ctx, q, tenant, ids)
	if err != nil {
		return nil, 0, err
	}
	today := core.Today()
	items := []any{}
	for _, l := range lots {
		quantity := decimal.Zero
		list := []any{}
		for _, b := range balances[l.id] {
			quantity = quantity.Add(b.quantity)
			list = append(list, b.view())
		}
		var expiration, manufacturing any
		expired := false
		if l.expiration != nil {
			expiration = core.FormatDate(*l.expiration)
			expired = l.expiration.Before(today)
		}
		if l.manufacturing != nil {
			manufacturing = core.FormatDate(*l.manufacturing)
		}
		items = append(items, core.Obj("id", l.id, "productId", l.product, "sku", l.sku, "name", l.name,
			"kind", l.kind, "code", l.code, "expirationDate", expiration, "manufacturingDate", manufacturing,
			"expired", expired, "quantity", core.Scaled(quantity, 4), "location", l.location, "balances", list,
			"createdAt", core.Instant(l.created)))
	}
	return items, total, nil
}

type lotPlace struct {
	warehouse, store      uuid.UUID
	code, name, storeName string
	quantity              decimal.Decimal
}

func (b lotPlace) view() *core.Object {
	return core.Obj("warehouseId", b.warehouse, "warehouseCode", b.code, "warehouseName", b.name,
		"storeId", b.store, "storeName", b.storeName, "quantity", core.Scaled(b.quantity, 4))
}

// lotBalances are the warehouses where each lot is (a balance that is not zero), by lot
func lotBalances(ctx context.Context, q core.Querier, tenant string, lots []uuid.UUID) (map[uuid.UUID][]lotPlace, error) {
	out := map[uuid.UUID][]lotPlace{}
	if len(lots) == 0 {
		return out, nil
	}
	rows, err := q.Query(ctx, `select lb.lot_id, lb.warehouse_id, w.code, w.name, w.store_id, s.name, lb.quantity
		from stock_lot_balance lb
		join warehouse w on w.tenant_id = lb.tenant_id and w.id = lb.warehouse_id
		join store s on s.tenant_id = w.tenant_id and s.id = w.store_id
		where lb.tenant_id = $1 and lb.lot_id = any($2) and lb.quantity <> 0
		order by lb.lot_id, w.code, lb.id`, tenant, lots)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	for rows.Next() {
		var lot uuid.UUID
		var b lotPlace
		if err := rows.Scan(&lot, &b.warehouse, &b.code, &b.name, &b.store, &b.storeName, &b.quantity); err != nil {
			return nil, core.DBErr(err)
		}
		out[lot] = append(out[lot], b)
	}
	return out, core.DBErr(rows.Err())
}

// Trace is every movement of the lot, oldest first: the quantity of the lot, the warehouse,
// the document (its code) and the partner of it (the supplier of a purchase, the customer of
// a sale or of a service order)
func Trace(ctx context.Context, q core.Querier, lot uuid.UUID) ([]any, error) {
	tenant, err := core.TenantOf(q)
	if err != nil {
		return nil, err
	}
	rows, err := q.Query(ctx, `select m.id, m.occurred_at, m.direction, m.reason, ml.quantity, m.warehouse_id, w.code, w.name,
			w.store_id, s.name, m.source_type, m.source_id, m.reversal_of, m.notes, m.created_by,
			coalesce(pr.code, so.code, os.code, st.code, ic.code),
			case when pr.id is not null then 'supplier' when so.id is not null or os.id is not null then 'customer' end,
			coalesce(pr.supplier_id, so.customer_id, os.customer_id),
			coalesce(sp.name, cs.name, so.customer_name, oc.name),
			coalesce(sp.document, cs.document, so.customer_document, oc.document)
		from stock_movement_lot ml
		join stock_movement m on m.tenant_id = ml.tenant_id and m.id = ml.movement_id
		join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id
		join store s on s.tenant_id = w.tenant_id and s.id = w.store_id
		left join purchase_receipt pr on m.source_type = 'purchase_receipt' and pr.tenant_id = m.tenant_id and pr.id = m.source_id
		left join partner sp on sp.tenant_id = pr.tenant_id and sp.id = pr.supplier_id
		left join sales_order so on m.source_type = 'sales_order' and so.tenant_id = m.tenant_id and so.id = m.source_id
		left join partner cs on cs.tenant_id = so.tenant_id and cs.id = so.customer_id
		left join service_order os on m.source_type = 'service_order' and os.tenant_id = m.tenant_id and os.id = m.source_id
		left join partner oc on oc.tenant_id = os.tenant_id and oc.id = os.customer_id
		left join stock_transfer st on m.source_type = 'stock_transfer' and st.tenant_id = m.tenant_id and st.id = m.source_id
		left join inventory_count ic on m.source_type = 'inventory_count' and ic.tenant_id = m.tenant_id and ic.id = m.source_id
		where ml.tenant_id = $1 and ml.lot_id = $2
		order by m.occurred_at, m.id`, tenant, lot)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	events := []any{}
	for rows.Next() {
		var id, warehouse, store uuid.UUID
		var occurred time.Time
		var direction, reason, code, name, storeName string
		var quantity decimal.Decimal
		var sourceType, notes, document, partnerRole, partnerName, partnerDocument *string
		var source, reversal, createdBy, partner *uuid.UUID
		if err := rows.Scan(&id, &occurred, &direction, &reason, &quantity, &warehouse, &code, &name, &store, &storeName,
			&sourceType, &source, &reversal, &notes, &createdBy, &document, &partnerRole, &partner, &partnerName,
			&partnerDocument); err != nil {
			return nil, core.DBErr(err)
		}
		events = append(events, core.Obj("movementId", id, "occurredAt", core.Instant(occurred), "direction", direction,
			"reason", reason, "quantity", core.Scaled(quantity, 4), "warehouseId", warehouse, "warehouseCode", code,
			"warehouseName", name, "storeId", store, "storeName", storeName, "sourceType", sourceType, "sourceId", source,
			"documentCode", document, "partnerRole", partnerRole, "partnerId", partner, "partnerName", partnerName,
			"partnerDocument", partnerDocument, "reversalOf", reversal, "notes", notes, "createdBy", createdBy))
	}
	return events, core.DBErr(rows.Err())
}

func (h handlers) lotFilter(o core.Origin) (*LotFilter, error) {
	p := uuidParams{o: o}
	f := LotFilter{Product: p.get("productId"), Warehouse: p.get("warehouseId"), Store: p.get("storeId"),
		Q: text(o, "q"), Code: text(o, "code"), Kind: text(o, "kind"), InStock: o.Flag("inStock"),
		ExpiresBefore: p.date("expiresBefore")}
	if p.err != nil {
		return nil, p.err
	}
	if f.Kind != "" && f.Kind != TrackingLot && f.Kind != TrackingSerial {
		return nil, core.BadRequest("Valor inválido no filtro 'kind'.")
	}
	return &f, nil
}

// listLots finds the lots and serial numbers, with where each one is
func (h handlers) listLots(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, err := h.app.Start(c, "stock.read")
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	page, size, err := core.Paging(o)
	if err != nil {
		return err
	}
	f, err := h.lotFilter(o)
	if err != nil {
		return err
	}
	var items []any
	var total int64
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		items, total, err = Lots(ctx, q, f, &Paged{page, size})
		return err
	}); err != nil {
		return err
	}
	return core.Page(c, o, items, page, size, total)
}

func (h handlers) oneLot(ctx context.Context, q core.Querier, id uuid.UUID) (any, error) {
	items, _, err := Lots(ctx, q, &LotFilter{IDs: []uuid.UUID{id}}, nil)
	if err != nil {
		return nil, err
	}
	if len(items) == 0 {
		return nil, core.NotFound()
	}
	return items[0], nil
}

// getLot is the lot (or serial number) and where it is
func (h handlers) getLot(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, id, err := h.app.StartWithID(c, "stock.read", "id")
	if err != nil {
		return err
	}
	var lot any
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		lot, err = h.oneLot(ctx, q, id)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, lot)
}

// traceLot is the lot and its path: every movement, oldest first, with its document and partner
func (h handlers) traceLot(c fiber.Ctx) error {
	ctx := c.Context()
	_, tenant, id, err := h.app.StartWithID(c, "stock.read", "id")
	if err != nil {
		return err
	}
	var lot any
	var events []any
	if err := h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		if lot, err = h.oneLot(ctx, q, id); err != nil {
			return err
		}
		events, err = Trace(ctx, q, id)
		return err
	}); err != nil {
		return err
	}
	return core.OK(c, core.Obj("lot", lot, "events", events))
}
