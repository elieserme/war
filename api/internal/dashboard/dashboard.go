// Package dashboard is the dashboard (04 §12.1): the sales of the period against the
// previous one, the open service orders, what is due today and overdue, the balances, the low
// stock and the top products; and the sales over time. The same visibility as the screens:
// without sales.view_all only the user's sales, without service_orders.view_all only their
// orders; titles and balances only with their read permissions.
package dashboard

import (
	"context"
	"net/http"
	"time"

	"github.com/danielgtaylor/huma/v2"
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

// Period is the period of the query: today, 7d, 30d, month or custom (dateFrom and dateTo)
type Period struct {
	Period   string `query:"period" enum:"today,7d,30d,month,custom" doc:"custom com dateFrom e dateTo, até 366 dias"`
	DateFrom string `query:"dateFrom" format:"date"`
	DateTo   string `query:"dateTo" format:"date"`
	StoreID  string `query:"storeId" format:"uuid" doc:"Só a loja"`
}

func periodOf(in Period, fallback string) (period, error) {
	today := core.Today()
	since := func(days int) period { return period{from: today.AddDate(0, 0, -days), to: today} }
	name := in.Period
	if name == "" {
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
	}
	// custom
	from, to := core.QueryDate(in.DateFrom), core.QueryDate(in.DateTo)
	if from == nil {
		return period{}, core.Invalid("query.dateFrom", "Informe a data (AAAA-MM-DD).")
	}
	if to == nil {
		return period{}, core.Invalid("query.dateTo", "Informe a data (AAAA-MM-DD).")
	}
	if to.Before(*from) || to.Sub(*from).Hours()/24 >= 366 {
		return period{}, core.Invalid("query.dateTo", "Período inválido (até 366 dias).")
	}
	return period{*from, *to}, nil
}

// sales is the completed sales of the period: in the store; without sales.view_all, the
// user's
func sales(caller *core.Caller, sel string, p period, store *uuid.UUID) *core.Query {
	q := core.NewQuery(sel + " where o.status = 'completed' and o.completed_at >= ")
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

func figuresOf(ctx context.Context, q core.Querier, caller *core.Caller, p period, store *uuid.UUID) (figures, error) {
	query := sales(caller, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store)
	var f figures
	if err := q.QueryRow(ctx, query.SQL(), query.Args...).Scan(&f.count, &f.total); err != nil {
		return f, core.DBErr(err)
	}
	f.total = f.total.Round(2)
	return f, nil
}

// SalesFigures are the completed sales of a period
type SalesFigures struct {
	Count         int64  `json:"count"`
	Total         string `json:"total" doc:"Com 2 casas"`
	AverageTicket string `json:"averageTicket"`
}

func (f figures) json() SalesFigures {
	average := decimal.Zero
	if f.count > 0 {
		average = f.total.DivRound(decimal.NewFromInt(f.count), 2)
	}
	return SalesFigures{Count: f.count, Total: core.Scaled(f.total, 2), AverageTicket: core.Scaled(average, 2)}
}

// ServiceOrderCount is how many service orders are in a status
type ServiceOrderCount struct {
	Status string `json:"status"`
	Count  int64  `json:"count"`
}

// DueAmounts is what is due today and what is overdue
type DueAmounts struct {
	Today   string `json:"today"`
	Overdue string `json:"overdue"`
}

// AccountBalance is the balance of an active account
type AccountBalance struct {
	ID             uuid.UUID `json:"id"`
	Name           string    `json:"name"`
	Kind           string    `json:"kind"`
	AccountBalance string    `json:"balance"`
}

// TopProduct is a product among the 5 that sold the most in the period
type TopProduct struct {
	ProductID uuid.UUID `json:"productId"`
	SKU       string    `json:"sku"`
	Name      string    `json:"name"`
	Quantity  string    `json:"quantity" doc:"Com 4 casas"`
	Total     string    `json:"total" doc:"Líquido do desconto rateado"`
}

func serviceOrders(ctx context.Context, q core.Querier, caller *core.Caller, store *uuid.UUID) ([]ServiceOrderCount, error) {
	if !caller.Can("service_orders.read") {
		return nil, nil
	}
	query := core.NewQuery("select status, count(*) from service_order where status = any(").Bind(openOrders).Push(")")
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
	out := []ServiceOrderCount{}
	for _, s := range openOrders {
		out = append(out, ServiceOrderCount{Status: s, Count: counts[s]})
	}
	return out, nil
}

// due is what is due today and what is overdue, of the open installments of the kind
func due(ctx context.Context, q core.Querier, kind string) (*DueAmounts, error) {
	var today, overdue decimal.Decimal
	err := q.QueryRow(ctx, `select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = $2), 0),
			coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < $2), 0)
		from financial_title t join financial_installment i on i.title_id = t.id
		where t.kind = $1 and i.status in ('open', 'partial') and i.due_date <= $2`, kind, core.Today()).Scan(&today, &overdue)
	if err != nil {
		return nil, core.DBErr(err)
	}
	return &DueAmounts{Today: core.Scaled(today.Round(2), 2), Overdue: core.Scaled(overdue.Round(2), 2)}, nil
}

func accounts(ctx context.Context, q core.Querier, store *uuid.UUID) ([]AccountBalance, error) {
	rows, err := q.Query(ctx, `select id, name, kind, current_balance from financial_account
		where active and ($1::uuid is null or store_id = $1 or store_id is null) order by name`, store)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	out := []AccountBalance{}
	for rows.Next() {
		var b AccountBalance
		var balance decimal.Decimal
		if err := rows.Scan(&b.ID, &b.Name, &b.Kind, &balance); err != nil {
			return nil, core.DBErr(err)
		}
		b.AccountBalance = core.Scaled(balance, 2)
		out = append(out, b)
	}
	return out, core.DBErr(rows.Err())
}

// lowStock is the products whose available quantity (of the store's warehouses) is below
// the minimum
func lowStock(ctx context.Context, q core.Querier, store *uuid.UUID) (int64, error) {
	var n int64
	err := q.QueryRow(ctx, `select count(*) from product p where p.active and p.controls_stock
		and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
		from stock_balance b join warehouse w on w.id = b.warehouse_id
		where b.product_id = p.id and ($1::uuid is null or w.store_id = $1)), 0)`, store).Scan(&n)
	return n, core.DBErr(err)
}

func top(ctx context.Context, q core.Querier, caller *core.Caller, p period, store *uuid.UUID) ([]TopProduct, error) {
	query := sales(caller, `select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
		from sales_order o join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id`, p, store)
	query.Push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5")
	rows, err := q.Query(ctx, query.SQL(), query.Args...)
	if err != nil {
		return nil, core.DBErr(err)
	}
	defer rows.Close()
	out := []TopProduct{}
	for rows.Next() {
		var t TopProduct
		var quantity, total decimal.Decimal
		if err := rows.Scan(&t.ProductID, &t.SKU, &t.Name, &quantity, &total); err != nil {
			return nil, core.DBErr(err)
		}
		t.Quantity, t.Total = core.Scaled(quantity, 4), core.Scaled(total, 2)
		out = append(out, t)
	}
	return out, core.DBErr(rows.Err())
}

type handlers struct{ app *core.App }

// SalesComparison is the sales of the period against the previous one of the same length
type SalesComparison struct {
	Current            SalesFigures `json:"current"`
	Previous           SalesFigures `json:"previous"`
	TotalChangePercent *string      `json:"totalChangePercent" doc:"Nulo sem vendas no período anterior"`
}

// DashboardSummary is the dashboard
type DashboardSummary struct {
	DateFrom        string              `json:"dateFrom" format:"date"`
	DateTo          string              `json:"dateTo" format:"date"`
	SalesComparison SalesComparison     `json:"sales"`
	ServiceOrders   []ServiceOrderCount `json:"serviceOrders" nullable:"true" doc:"Nulo sem service_orders.read"`
	Receivable      *DueAmounts         `json:"receivable" doc:"Nulo sem financial_titles.read"`
	Payable         *DueAmounts         `json:"payable" doc:"Nulo sem financial_titles.read"`
	Accounts        []AccountBalance    `json:"accounts" nullable:"true" doc:"Nulo sem financial_accounts.read"`
	LowStock        int64               `json:"lowStock" doc:"Os produtos abaixo do mínimo"`
	TopProducts     []TopProduct        `json:"topProducts"`
}

func (h handlers) summary(ctx context.Context, in *Period) (*core.Out[DashboardSummary], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	store := core.QueryUUID(in.StoreID)
	current, err := periodOf(*in, "today")
	if err != nil {
		return nil, err
	}
	out := DashboardSummary{DateFrom: core.FormatDate(current.from), DateTo: core.FormatDate(current.to)}
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
		now, err := figuresOf(ctx, q, caller, current, store)
		if err != nil {
			return err
		}
		before, err := figuresOf(ctx, q, caller, current.previous(), store)
		if err != nil {
			return err
		}
		out.SalesComparison = SalesComparison{Current: now.json(), Previous: before.json()}
		if !before.total.IsZero() {
			change := core.Scaled(now.total.Sub(before.total).Shift(2).DivRound(before.total, 2), 2)
			out.SalesComparison.TotalChangePercent = &change
		}
		if caller.Can("financial_titles.read") {
			if out.Receivable, err = due(ctx, q, "receivable"); err != nil {
				return err
			}
			if out.Payable, err = due(ctx, q, "payable"); err != nil {
				return err
			}
		}
		if caller.Can("financial_accounts.read") {
			if out.Accounts, err = accounts(ctx, q, store); err != nil {
				return err
			}
		}
		if out.ServiceOrders, err = serviceOrders(ctx, q, caller, store); err != nil {
			return err
		}
		if out.LowStock, err = lowStock(ctx, q, store); err != nil {
			return err
		}
		out.TopProducts, err = top(ctx, q, caller, current, store)
		return err
	})
	if err != nil {
		return nil, err
	}
	return core.Typed(out), nil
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

type chartInput struct {
	Period
	GroupBy string `query:"groupBy" enum:"day,week,month" default:"day"`
}

// SalesPoint is the completed sales of a day, a week (from Monday) or a month
type SalesPoint struct {
	Date  string `json:"date" format:"date"`
	Count int64  `json:"count"`
	Total string `json:"total"`
}

func (h handlers) salesChart(ctx context.Context, in *chartInput) (*core.Out[[]SalesPoint], error) {
	caller := core.CallerOf(ctx)
	tenant, err := caller.Company()
	if err != nil {
		return nil, err
	}
	store := core.QueryUUID(in.StoreID)
	current, err := periodOf(in.Period, "30d")
	if err != nil {
		return nil, err
	}
	by := in.GroupBy
	// Every bucket of the period, also the ones without sales
	var days []time.Time
	counts := map[time.Time]int64{}
	totals := map[time.Time]decimal.Decimal{}
	for day := bucket(current.from, by); !day.After(current.to); day = next(day, by) {
		days = append(days, day)
		totals[day] = decimal.Zero
	}
	query := sales(caller, "select o.completed_at, o.total from sales_order o", current, store)
	err = h.app.DB.Read(ctx, tenant, func(q core.Querier) error {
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
		return nil, err
	}
	points := []SalesPoint{}
	for _, day := range days {
		points = append(points, SalesPoint{Date: core.FormatDate(day), Count: counts[day],
			Total: core.Scaled(totals[day].Round(2), 2)})
	}
	return core.Typed(points), nil
}

func Routes(app *core.App, api huma.API) {
	h := handlers{app: app}
	read := core.Auth("dashboard.read")
	huma.Register(api, core.Op(http.MethodGet, "/v1/dashboard/summary", "summary-dashboard", "Dashboard",
		"As vendas do período contra o anterior, as OS, o vencido, os saldos, o estoque baixo e os mais vendidos",
		read), h.summary)
	huma.Register(api, core.Op(http.MethodGet, "/v1/dashboard/sales-chart", "sales-chart-dashboard", "Dashboard",
		"As vendas no tempo, por dia, semana ou mês (30d por padrão)", read), h.salesChart)
}
