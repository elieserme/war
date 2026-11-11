// Package dashboard is the dashboard (04 §12.1): the sales of the period against the
// previous one, the open service orders, what is due today and overdue, the balances, the low
// stock and the top products; and the sales over time. The same visibility as the screens:
// without sales.view_all only the user's sales, without service_orders.view_all only their
// orders; titles and balances only with their read permissions.
package dashboard

import (
	"context"
	"slices"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/google/uuid"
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

// sales is the completed sales of the period: in the store; without sales.view_all, the
// user's
func sales(tenant string, caller *core.Caller, sel string, p period, store *uuid.UUID) *core.Query {
	q := core.NewQuery(sel + " where o.tenant_id = ").Bind(tenant).
		Push(" and o.status = 'completed' and o.completed_at >= ")
	q.Bind(core.StartOfDay(p.from)).Push(" and o.completed_at < ").Bind(core.StartOfDay(p.to.AddDate(0, 0, 1)))
	if store != nil {
		q.Push(" and o.store_id = ").Bind(*store)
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

func figuresOf(ctx context.Context, q core.Querier, caller *core.Caller, tenant string, p period, store *uuid.UUID) (figures, error) {
	query := sales(tenant, caller, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store)
	var f figures
	if err := q.QueryRow(ctx, query.SQL(), query.Args...).Scan(&f.count, &f.total); err != nil {
		return f, core.DBErr(err)
	}
	f.total = f.total.Round(2)
	return f, nil
}

func (f figures) json() *core.Object {
	average := decimal.Zero
	if f.count > 0 {
		average = f.total.DivRound(decimal.NewFromInt(f.count), 2)
	}
	return core.Obj("count", f.count, "total", core.Scaled(f.total, 2), "averageTicket", core.Scaled(average, 2))
}

func serviceOrders(ctx context.Context, q core.Querier, caller *core.Caller, tenant string, store *uuid.UUID) (any, error) {
	if !caller.Can("service_orders.read") {
		return nil, nil
	}
	query := core.NewQuery("select status, count(*) from service_order where tenant_id = ").Bind(tenant).
		Push(" and status = any(").Bind(openOrders).Push(")")
	if store != nil {
		query.Push(" and store_id = ").Bind(*store)
	}
	if !caller.Can("service_orders.view_all") {
		query.Push(" and (technician_id = ").Bind(caller.UserID).Push(" or attendant_id = ").Bind(caller.UserID).Push(")")
	}
	query.Push(" group by status")
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	counts := map[string]int64{}
	for rows.Next() {
		var s string
		var n int64
		if err := rows.Scan(&s, &n); err != nil {
			return nil, core.DBErr(err)
		}
		counts[s] = n
	}
	if err := rows.Err(); err != nil {
		return nil, core.DBErr(err)
	}
	out := []any{}
	for _, s := range openOrders {
		out = append(out, core.Obj("status", s, "count", counts[s]))
	}
	return out, nil
}

// due is what is due today and what is overdue, of the open installments of the kind
func due(ctx context.Context, q core.Querier, tenant, kind string) (any, error) {
	var today, overdue decimal.Decimal
	err := q.QueryRow(ctx, `select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = $3), 0),
			coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < $3), 0)
		from financial_title t join financial_installment i on i.title_id = t.id
		where t.tenant_id = $1 and t.kind = $2 and i.status in ('open', 'partial') and i.due_date <= $3`,
		tenant, kind, core.Today()).Scan(&today, &overdue)
	if err != nil {
		return nil, core.DBErr(err)
	}
	return core.Obj("today", core.Scaled(today.Round(2), 2), "overdue", core.Scaled(overdue.Round(2), 2)), nil
}

func accounts(ctx context.Context, q core.Querier, tenant string, store *uuid.UUID) (any, error) {
	rows, err := q.Query(ctx, `select id, name, kind, current_balance from financial_account
		where tenant_id = $1 and active and ($2::uuid is null or store_id = $2 or store_id is null) order by name`, tenant, store)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	out := []any{}
	for rows.Next() {
		var id uuid.UUID
		var name, kind string
		var balance decimal.Decimal
		if err := rows.Scan(&id, &name, &kind, &balance); err != nil {
			return nil, core.DBErr(err)
		}
		out = append(out, core.Obj("id", id, "name", name, "kind", kind, "balance", core.Scaled(balance, 2)))
	}
	return out, core.DBErr(rows.Err())
}

// lowStock is the products whose available quantity (of the store's warehouses) is below
// the minimum
func lowStock(ctx context.Context, q core.Querier, tenant string, store *uuid.UUID) (int64, error) {
	var n int64
	err := q.QueryRow(ctx, `select count(*) from product p where p.tenant_id = $1 and p.active and p.controls_stock
		and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
		from stock_balance b join warehouse w on w.id = b.warehouse_id
		where b.tenant_id = $1 and b.product_id = p.id and ($2::uuid is null or w.store_id = $2)), 0)`,
		tenant, store).Scan(&n)
	return n, core.DBErr(err)
}

func top(ctx context.Context, q core.Querier, caller *core.Caller, tenant string, p period, store *uuid.UUID) (any, error) {
	query := sales(tenant, caller, `select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
		from sales_order o join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id`, p, store)
	query.Push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5")
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	out := []any{}
	for rows.Next() {
		var id uuid.UUID
		var sku, name string
		var quantity, total decimal.Decimal
		if err := rows.Scan(&id, &sku, &name, &quantity, &total); err != nil {
			return nil, core.DBErr(err)
		}
		out = append(out, core.Obj("productId", id, "sku", sku, "name", name, "quantity", core.Scaled(quantity, 4),
			"total", core.Scaled(total, 2)))
	}
	return out, core.DBErr(rows.Err())
}

type handlers struct{ app *core.App }

func (h handlers) start(c fiber.Ctx) (*core.Caller, string, *uuid.UUID, error) {
	caller, err := h.app.Authenticate(c)
	if err != nil {
		return nil, "", nil, err
	}
	if err := caller.Require("dashboard.read"); err != nil {
		return nil, "", nil, err
	}
	store, err := core.OriginOf(c).UUIDParam("storeId")
	if err != nil {
		return nil, "", nil, err
	}
	tenant, err := caller.Company()
	return caller, tenant, store, err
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
	var out *core.Object
	err = h.app.DB.Read(ctx, func(q core.Querier) error {
		now, err := figuresOf(ctx, q, caller, tenant, current, store)
		if err != nil {
			return err
		}
		before, err := figuresOf(ctx, q, caller, tenant, current.previous(), store)
		if err != nil {
			return err
		}
		var change any
		if !before.total.IsZero() {
			change = core.Scaled(now.total.Sub(before.total).Shift(2).DivRound(before.total, 2), 2)
		}
		var receivable, payable, balances any
		if caller.Can("financial_titles.read") {
			if receivable, err = due(ctx, q, tenant, "receivable"); err != nil {
				return err
			}
			if payable, err = due(ctx, q, tenant, "payable"); err != nil {
				return err
			}
		}
		if caller.Can("financial_accounts.read") {
			if balances, err = accounts(ctx, q, tenant, store); err != nil {
				return err
			}
		}
		orders, err := serviceOrders(ctx, q, caller, tenant, store)
		if err != nil {
			return err
		}
		low, err := lowStock(ctx, q, tenant, store)
		if err != nil {
			return err
		}
		products, err := top(ctx, q, caller, tenant, current, store)
		if err != nil {
			return err
		}
		out = core.Obj("dateFrom", core.FormatDate(current.from), "dateTo", core.FormatDate(current.to),
			"sales", core.Obj("current", now.json(), "previous", before.json(), "totalChangePercent", change),
			"serviceOrders", orders, "receivable", receivable, "payable", payable, "accounts", balances,
			"lowStock", low, "topProducts", products)
		return nil
	})
	if err != nil {
		return err
	}
	return core.OK(c, out)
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

var saoPaulo = time.FixedZone("BRT", -3*3600)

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
	query := sales(tenant, caller, "select o.completed_at, o.total from sales_order o", current, store)
	err = h.app.DB.Read(ctx, func(q core.Querier) error {
		rows, err := q.Query(ctx, query.SQL(), query.Args...)
		if err != nil {
			return core.DBErr(err)
		}
		defer rows.Close()
		for rows.Next() {
			var at time.Time
			var total decimal.Decimal
			if err := rows.Scan(&at, &total); err != nil {
				return core.DBErr(err)
			}
			y, m, d := at.In(saoPaulo).Date()
			day := bucket(time.Date(y, m, d, 0, 0, 0, 0, time.UTC), by)
			if _, ok := totals[day]; ok {
				counts[day]++
				totals[day] = totals[day].Add(total)
			}
		}
		return core.DBErr(rows.Err())
	})
	if err != nil {
		return err
	}
	points := []any{}
	for _, day := range days {
		points = append(points, core.Obj("date", core.FormatDate(day), "count", counts[day],
			"total", core.Scaled(totals[day].Round(2), 2)))
	}
	return core.OK(c, points)
}

func Routes(app *core.App, e *fiber.App) {
	h := handlers{app: app}
	e.Get("/v1/dashboard/summary", h.summary)
	e.Get("/v1/dashboard/sales-chart", h.salesChart)
}
