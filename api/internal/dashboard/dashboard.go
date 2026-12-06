// Package dashboard is the dashboard (04 §12.1): the sales of the period against the
// previous one, the open service orders, what is due today and overdue, the balances, the low
// stock and the top products; and the sales over time. The same visibility as the screens:
// without sales.view_all only the user's sales, without service_orders.view_all only their
// orders; titles and balances only with their read permissions.
package dashboard

import (
	"slices"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

var openOrders = []string{"open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"}

type period struct{ from, to time.Time }

// previous is the period of the same length right before
func (p period) previous() period {
	days := int(p.to.Sub(p.from).Hours()/24) + 1
	return period{from: p.from.AddDate(0, 0, -days), to: p.from.AddDate(0, 0, -1)}
}

func periodOf(o core.Origin, fallback string) (period, error) {
	today := core.Today()
	since := func(days int) period { return period{from: today.AddDate(0, 0, -days), to: today} }
	name, ok := o.Param("period")
	if !ok {
		name = fallback
	}
	switch name {
	case "today":
		return since(0), nil
	case "7d":
		return since(6), nil
	case "30d":
		return since(29), nil
	case "month":
		return period{from: today.AddDate(0, 0, 1-today.Day()), to: today}, nil
	case "custom":
		date := func(name string) (time.Time, error) {
			text, _ := o.Param(name)
			d, ok := core.ParseDate(text)
			if !ok {
				return d, core.Invalid(name, "Informe a data (AAAA-MM-DD).")
			}
			return d, nil
		}
		from, err := date("dateFrom")
		if err != nil {
			return period{}, err
		}
		to, err := date("dateTo")
		if err != nil {
			return period{}, err
		}
		if to.Before(from) || to.Sub(from).Hours()/24 >= 366 {
			return period{}, core.Invalid("dateTo", "Período inválido (até 366 dias).")
		}
		return period{from, to}, nil
	}
	return period{}, core.Invalid("period", "Use today, 7d, 30d, month ou custom.")
}

// sales is the completed sales of the period: in the store (and within the caller's store scope);
// without sales.view_all, only the user's
func sales(caller *core.Caller, sel string, p period, store *uuid.UUID) *core.Query {
	q := core.NewQuery(sel + " where o.tenant_id = ").Bind(caller.CompanyID).
		Push(" and o.status = 'completed' and o.completed_at >= ")
	q.Bind(core.StartOfDay(p.from)).Push(" and o.completed_at < ").Bind(core.StartOfDay(p.to.AddDate(0, 0, 1)))
	if store != nil {
		q.Push(" and o.store_id = ").Bind(*store)
	} else if scope := caller.StoreScope(); len(scope) > 0 {
		q.Push(" and o.store_id = any(").Bind(scope).Push(")")
	}
	if !caller.Can("sales.view_all") {
		q.Push(" and o.seller_id = ").Bind(caller.UserID)
	}
	return q
}

type figures struct {
	count int64
	total decimal.Decimal
}

// The figures of the summary are queued on one batch (one round trip): each function queues
// its statement and answers where its result will be once the batch has run

func figuresOf(b *pgx.Batch, caller *core.Caller, p period, store *uuid.UUID) *figures {
	f := &figures{}
	if !caller.Can("sales.read") {
		return f
	}
	query := sales(caller, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store)
	b.Queue(query.SQL(), query.Args...).QueryRow(func(row pgx.Row) error {
		if err := row.Scan(&f.count, &f.total); err != nil {
			return err
		}
		f.total = f.total.Round(2)
		return nil
	})
	return f
}

func (f figures) json() *core.Object {
	average := decimal.Zero
	if f.count > 0 {
		average = f.total.DivRound(decimal.NewFromInt(f.count), 2)
	}
	return core.Obj("count", f.count, "total", core.Scaled(f.total, 2), "averageTicket", core.Scaled(average, 2))
}

func serviceOrders(b *pgx.Batch, tenant string, caller *core.Caller, store *uuid.UUID) *any {
	out := new(any)
	if !caller.Can("service_orders.read") {
		return out
	}
	query := core.NewQuery("select status, count(*) from service_order where tenant_id = ").Bind(tenant).
		Push(" and status = any(").Bind(openOrders).Push(")")
	if store != nil {
		query.Push(" and store_id = ").Bind(*store)
	} else if scope := caller.StoreScope(); len(scope) > 0 {
		query.Push(" and store_id = any(").Bind(scope).Push(")")
	}
	if !caller.Can("service_orders.view_all") {
		query.Push(" and (technician_id = ").Bind(caller.UserID).Push(" or attendant_id = ").Bind(caller.UserID).Push(")")
	}
	query.Push(" group by status")
	b.Queue(query.SQL(), query.Args...).Query(func(rows pgx.Rows) error {
		counts := map[string]int64{}
		for rows.Next() {
			var s string
			var n int64
			if err := rows.Scan(&s, &n); err != nil {
				return err
			}
			counts[s] = n
		}
		list := []any{}
		for _, s := range openOrders {
			list = append(list, core.Obj("status", s, "count", counts[s]))
		}
		*out = list
		return nil
	})
	return out
}

// due is what is due today and what is overdue, of the open installments of the kind
func due(b *pgx.Batch, tenant, kind string) *any {
	out := new(any)
	b.Queue(`select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = $2), 0),
			coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < $2), 0)
		from financial_title t join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id
		where t.tenant_id = $3 and t.kind = $1 and i.status in ('open', 'partial') and i.due_date <= $2`,
		kind, core.Today(), tenant).QueryRow(func(row pgx.Row) error {
		var today, overdue decimal.Decimal
		if err := row.Scan(&today, &overdue); err != nil {
			return err
		}
		*out = core.Obj("today", core.Scaled(today.Round(2), 2), "overdue", core.Scaled(overdue.Round(2), 2))
		return nil
	})
	return out
}

func accounts(b *pgx.Batch, caller *core.Caller, tenant string, store *uuid.UUID) *any {
	out := new(any)
	q := core.NewQuery(`select id, name, kind, current_balance from financial_account where tenant_id = `).Bind(tenant).Push(" and active")
	if store != nil {
		q.Push(" and (store_id = ").Bind(*store).Push(" or store_id is null)")
	} else if scope := caller.StoreScope(); len(scope) > 0 {
		q.Push(" and (store_id = any(").Bind(scope).Push(") or store_id is null)")
	}
	q.Push(" order by name")
	b.Queue(q.SQL(), q.Args...).
		Query(func(rows pgx.Rows) error {
			list := []any{}
			for rows.Next() {
				var id uuid.UUID
				var name, kind string
				var balance decimal.Decimal
				if err := rows.Scan(&id, &name, &kind, &balance); err != nil {
					return err
				}
				list = append(list, core.Obj("id", id, "name", name, "kind", kind, "balance", core.Scaled(balance, 2)))
			}
			*out = list
			return nil
		})
	return out
}

// lowStock is the products whose available quantity (of the store's warehouses) is below
// the minimum
func lowStock(b *pgx.Batch, caller *core.Caller, tenant string, store *uuid.UUID) *int64 {
	n := new(int64)
	if !caller.Can("stock.read") && !caller.Can("products.read") {
		return n
	}
	q := core.NewQuery(`select count(*) from product p where p.tenant_id = `).Bind(tenant).Push(` and p.active and p.controls_stock
		and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
		from stock_balance b join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
		where b.tenant_id = p.tenant_id and b.product_id = p.id`)
	if store != nil {
		q.Push(" and w.store_id = ").Bind(*store)
	} else if scope := caller.StoreScope(); len(scope) > 0 {
		q.Push(" and w.store_id = any(").Bind(scope).Push(")")
	}
	q.Push("), 0)")
	b.Queue(q.SQL(), q.Args...).QueryRow(func(row pgx.Row) error { return row.Scan(n) })
	return n
}

// toReview is the sales made offline that took more stock than there was, not checked yet
// (docs/12 §4.2), that the caller sees
func toReview(b *pgx.Batch, caller *core.Caller, store *uuid.UUID) *int64 {
	n := new(int64)
	if !caller.Can("sales.read") {
		return n
	}
	query := core.NewQuery("select count(*) from sales_order o where o.tenant_id = ").Bind(caller.CompanyID).
		Push(" and o.stock_review and o.status <> 'cancelled'")
	if store != nil {
		query.Push(" and o.store_id = ").Bind(*store)
	} else if scope := caller.StoreScope(); len(scope) > 0 {
		query.Push(" and o.store_id = any(").Bind(scope).Push(")")
	}
	if !caller.Can("sales.view_all") {
		query.Push(" and o.seller_id = ").Bind(caller.UserID)
	}
	b.Queue(query.SQL(), query.Args...).QueryRow(func(row pgx.Row) error { return row.Scan(n) })
	return n
}

func top(b *pgx.Batch, caller *core.Caller, p period, store *uuid.UUID) *any {
	var empty any = []any{}
	out := &empty
	if !caller.Can("sales.read") {
		return out
	}
	query := sales(caller, `select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
		from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id
		join product p on p.tenant_id = i.tenant_id and p.id = i.product_id`, p, store)
	query.Push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5")
	b.Queue(query.SQL(), query.Args...).Query(func(rows pgx.Rows) error {
		list := []any{}
		for rows.Next() {
			var id uuid.UUID
			var sku, name string
			var quantity, total decimal.Decimal
			if err := rows.Scan(&id, &sku, &name, &quantity, &total); err != nil {
				return err
			}
			list = append(list, core.Obj("productId", id, "sku", sku, "name", name, "quantity", core.Scaled(quantity, 4),
				"total", core.Scaled(total, 2)))
		}
		*out = list
		return nil
	})
	return out
}

type handlers struct{ app *core.App }

func (h handlers) start(c fiber.Ctx) (*core.Caller, string, *uuid.UUID, error) {
	caller, tenant, err := h.app.Start(c, "dashboard.read")
	if err != nil {
		return nil, "", nil, err
	}
	store, err := core.OriginOf(c).UUIDParam("storeId")
	if err != nil {
		return nil, "", nil, err
	}
	if store != nil && !caller.AllowedStore(*store) {
		return nil, "", nil, core.Forbidden("store_forbidden", "Você não tem acesso a esta loja.")
	}
	return caller, tenant, store, nil
}

func (h handlers) summary(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, store, err := h.start(c)
	if err != nil {
		return err
	}
	current, err := periodOf(core.OriginOf(c), "today")
	if err != nil {
		return err
	}
	b := &pgx.Batch{}
	now := figuresOf(b, caller, current, store)
	before := figuresOf(b, caller, current.previous(), store)
	var receivable, payable, balances *any
	if caller.Can("financial_titles.read") {
		receivable, payable = due(b, tenant, "receivable"), due(b, tenant, "payable")
	}
	if caller.Can("financial_accounts.read") {
		balances = accounts(b, caller, tenant, store)
	}
	orders := serviceOrders(b, tenant, caller, store)
	low := lowStock(b, caller, tenant, store)
	review := toReview(b, caller, store)
	products := top(b, caller, current, store)
	if b.Len() > 0 {
		err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
			return core.DBErr(q.SendBatch(ctx, b).Close())
		})
		if err != nil {
			return err
		}
	}
	var change any
	if !before.total.IsZero() {
		change = core.Scaled(now.total.Sub(before.total).Shift(2).DivRound(before.total, 2), 2)
	}
	out := core.Obj("dateFrom", core.FormatDate(current.from), "dateTo", core.FormatDate(current.to),
		"sales", core.Obj("current", now.json(), "previous", before.json(), "totalChangePercent", change),
		"serviceOrders", *orders, "receivable", value(receivable), "payable", value(payable), "accounts", value(balances),
		"lowStock", *low, "salesToReview", *review, "topProducts", *products)
	return core.OK(c, out)
}

// value is the result of a figure, nil when it was not asked for (no permission)
func value(v *any) any {
	if v == nil {
		return nil
	}
	return *v
}

func bucket(day time.Time, by string) time.Time {
	switch by {
	case "week":
		return day.AddDate(0, 0, -((int(day.Weekday()) + 6) % 7))
	case "month":
		return day.AddDate(0, 0, 1-day.Day())
	}
	return day
}

func next(day time.Time, by string) time.Time {
	switch by {
	case "week":
		return day.AddDate(0, 0, 7)
	case "month":
		return day.AddDate(0, 1, 0)
	}
	return day.AddDate(0, 0, 1)
}

func (h handlers) salesChart(c fiber.Ctx) error {
	ctx := c.Context()
	caller, tenant, store, err := h.start(c)
	if err != nil {
		return err
	}
	o := core.OriginOf(c)
	current, err := periodOf(o, "30d")
	if err != nil {
		return err
	}
	by, ok := o.Param("groupBy")
	if !ok {
		by = "day"
	}
	if !slices.Contains([]string{"day", "week", "month"}, by) {
		return core.Invalid("groupBy", "Use day, week ou month.")
	}
	// Every bucket of the period, also the ones without sales
	var days []time.Time
	counts := map[time.Time]int64{}
	totals := map[time.Time]decimal.Decimal{}
	for day := bucket(current.from, by); !day.After(current.to); day = next(day, by) {
		days = append(days, day)
		totals[day] = decimal.Zero
	}
	if caller.Can("sales.read") {
		// The sales summed by day of São Paulo (UTC-3) in the database, then into the buckets
		query := sales(caller, "select ((o.completed_at at time zone 'UTC') - interval '3 hours')::date, count(*), sum(o.total) from sales_order o",
			current, store)
		query.Push(" group by 1")
		err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
			rows, err := q.Query(ctx, query.SQL(), query.Args...)
			if err != nil {
				return core.DBErr(err)
			}
			defer rows.Close()
			for rows.Next() {
				var at time.Time
				var count int64
				var total decimal.Decimal
				if err := rows.Scan(&at, &count, &total); err != nil {
					return core.DBErr(err)
				}
				day := bucket(time.Date(at.Year(), at.Month(), at.Day(), 0, 0, 0, 0, time.UTC), by)
				if _, ok := totals[day]; ok {
					counts[day] += count
					totals[day] = totals[day].Add(total)
				}
			}
			return core.DBErr(rows.Err())
		})
		if err != nil {
			return err
		}
	}
	points := []any{}
	for _, day := range days {
		points = append(points, core.Obj("date", core.FormatDate(day), "count", counts[day],
			"total", core.Scaled(totals[day].Round(2), 2)))
	}
	return core.OK(c, points)
}

func Routes(app *core.App, e *core.Router) {
	h := handlers{app: app}
	e.GET("/v1/dashboard/summary", h.summary)
	e.GET("/v1/dashboard/sales-chart", h.salesChart)
}
