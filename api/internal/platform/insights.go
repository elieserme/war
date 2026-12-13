package platform

import (
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/shopspring/decimal"

	"decisao/internal/core"
)

// The dashboard and the reports of the platform (10 §4.2, phase P6), for the operators. The
// months are those of São Paulo. The money:
//   - MRR now: the monthly price of each paying subscription, with its discount while it
//     lasts; paying is active, past_due, or in the trial with its first month paid ahead
//     (the status turns active only when that month starts); read_only is not;
//   - received: what the invoices paid in the month brought (paid_amount, by paid_at), less
//     the refunds made in the month;
//   - MRR of a past month (report mrr): the invoices of that month's period that were paid,
//     amount less discount (the subscriptions keep no history of their prices).
// The invoices keep company_name, so the companies deleted after the retention stay in them.

const zone = "America/Sao_Paulo"

// monthOf is the first instant of the month of "YYYY-MM" in São Paulo
func monthOf(text string) (time.Time, bool) {
	t, err := time.ParseInLocation("2006-01", text, core.SaoPaulo)
	return t, err == nil
}

func thisMonth(now time.Time) time.Time {
	local := now.In(core.SaoPaulo)
	return time.Date(local.Year(), local.Month(), 1, 0, 0, 0, 0, core.SaoPaulo)
}

// effectivePrice is the monthly price of the subscription s of the plan p, with its discount
// paying is a subscription s that brings money (see above)
const paying = "(s.status in ('active', 'past_due') or (s.status = 'trialing' and s.last_paid_at is not null))"

const effectivePrice = `p.price * (1 - coalesce(case when s.discount_until is null or s.discount_until > now()
	then s.discount_percent end, 0) / 100)`

func money(d decimal.Decimal) string { return core.Scaled(d, 2) }

// dashboard is GET /v1/platform/dashboard?month=YYYY-MM: the numbers of the month (default
// the current one) and of now
func (h *handlers) dashboard(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	start := thisMonth(time.Now())
	if text := c.Query("month"); text != "" {
		var ok bool
		if start, ok = monthOf(text); !ok {
			return core.Invalid("month", "Use AAAA-MM.")
		}
	}
	end := start.AddDate(0, 1, 0)
	view := core.Obj("month", start.Format("2006-01"))
	if err := h.read(ctx, func(db core.Querier) error {
		var total, blocked, none, trialing, active, pastDue, readOnly, canceled int64
		if err := db.QueryRow(ctx, `select count(*), count(*) filter (where c.status = 'suspended'),
				count(*) filter (where s.company_id is null), count(*) filter (where s.status = 'trialing'),
				count(*) filter (where s.status = 'active'), count(*) filter (where s.status = 'past_due'),
				count(*) filter (where s.status = 'read_only'), count(*) filter (where s.status = 'canceled')
			from company c left join subscription s on s.company_id = c.id`).Scan(&total, &blocked, &none, &trialing,
			&active, &pastDue, &readOnly, &canceled); err != nil {
			return core.DBErr(err)
		}
		view.Set("companies", core.Obj("total", total, "blocked", blocked, "withoutSubscription", none, "trialing", trialing,
			"active", active, "pastDue", pastDue, "readOnly", readOnly, "canceled", canceled))
		var mrr decimal.Decimal
		var payingCount int64
		if err := db.QueryRow(ctx, `select coalesce(sum(`+effectivePrice+`), 0), count(*) from subscription s
			join plan p on p.id = s.plan_id where `+paying).Scan(&mrr, &payingCount); err != nil {
			return core.DBErr(err)
		}
		view.Set("mrr", money(mrr))
		view.Set("payingCompanies", payingCount)
		var received, refunded, commissions decimal.Decimal
		if err := db.QueryRow(ctx, `select
				coalesce((select sum(paid_amount) from invoice where paid_at >= $1 and paid_at < $2), 0),
				coalesce((select sum(amount) from invoice_refund where created_at >= $1 and created_at < $2), 0),
				coalesce((select sum(amount) from partner_commission where created_at >= $1 and created_at < $2), 0)`,
			start, end).Scan(&received, &refunded, &commissions); err != nil {
			return core.DBErr(err)
		}
		view.Set("revenue", core.Obj("received", money(received), "refunded", money(refunded),
			"net", money(received.Sub(refunded)), "commissions", money(commissions)))
		var signups, ended, converted, cancellations int64
		if err := db.QueryRow(ctx, `select
				(select count(*) from company where created_at >= $1 and created_at < $2),
				(select count(*) from subscription where trial_ends_at >= $1 and trial_ends_at < least($2, now())),
				(select count(*) from subscription s where s.trial_ends_at >= $1 and s.trial_ends_at < least($2, now())
					and exists (select 1 from invoice i where i.company_id = s.company_id and i.paid_amount > 0)),
				(select count(*) from company_deletion where deleted_at >= $1 and deleted_at < $2)
					+ (select count(*) from subscription where status = 'canceled' and updated_at >= $1 and updated_at < $2)`,
			start, end).Scan(&signups, &ended, &converted, &cancellations); err != nil {
			return core.DBErr(err)
		}
		view.Set("signups", signups)
		var rate any
		if ended > 0 {
			rate = money(decimal.NewFromInt(converted * 100).Div(decimal.NewFromInt(ended)))
		}
		view.Set("trialConversion", core.Obj("ended", ended, "converted", converted, "rate", rate))
		view.Set("cancellations", cancellations)
		var overdueCompanies int64
		var overdue decimal.Decimal
		if err := db.QueryRow(ctx, `select count(distinct company_id), coalesce(sum(total), 0) from invoice
			where status = 'open' and due_at < now()`).Scan(&overdueCompanies, &overdue); err != nil {
			return core.DBErr(err)
		}
		view.Set("overdue", core.Obj("companies", overdueCompanies, "amount", money(overdue)))
		return nil
	}); err != nil {
		return err
	}
	return core.OK(c, view)
}

// column is a column of a report: its key in the rows, its title and its type (text, money,
// integer, percent, date, instant, month)
type column struct{ key, label, kind string }

type report struct {
	title   string
	columns []column
	// ranged: the report takes from and to; else it is of now
	ranged bool
	// query answers the cells in the order of the columns; $1 and $2 are the range
	query string
	// totals: a last line with the sums of the money and the counts
	totals bool
}

var reports = map[string]report{
	"revenue": {title: "Receita por mês", ranged: true, totals: true, columns: []column{
		{"month", "Mês", "month"}, {"invoiced", "Faturado", "money"}, {"received", "Recebido", "money"},
		{"refunded", "Reembolsado", "money"}, {"net", "Líquido", "money"}, {"commissions", "Comissões", "money"},
		{"payingCompanies", "Empresas pagantes", "integer"}},
		query: `with months as (select generate_series(($1::timestamptz at time zone '` + zone + `'),
				($2::timestamptz at time zone '` + zone + `') - interval '1 month', interval '1 month') as m)
			select to_char(m, 'YYYY-MM'),
				coalesce((select sum(total) from invoice i where i.status <> 'void'
					and date_trunc('month', i.period_start at time zone '` + zone + `') = m), 0),
				coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '` + zone + `') = m), 0),
				coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '` + zone + `') = m), 0),
				coalesce((select sum(paid_amount) from invoice i where date_trunc('month', i.paid_at at time zone '` + zone + `') = m), 0)
					- coalesce((select sum(amount) from invoice_refund r where date_trunc('month', r.created_at at time zone '` + zone + `') = m), 0),
				coalesce((select sum(amount) from partner_commission c where date_trunc('month', c.created_at at time zone '` + zone + `') = m), 0),
				(select count(distinct company_id) from invoice i where i.paid_amount > 0
					and date_trunc('month', i.paid_at at time zone '` + zone + `') = m)
			from months order by m`},
	"mrr": {title: "MRR por mês", ranged: true, columns: []column{
		{"month", "Mês", "month"}, {"mrr", "MRR", "money"}, {"companies", "Empresas", "integer"},
		{"averageTicket", "Tíquete médio", "money"}},
		query: `with months as (select generate_series(($1::timestamptz at time zone '` + zone + `'),
				($2::timestamptz at time zone '` + zone + `') - interval '1 month', interval '1 month') as m),
			paid as (select date_trunc('month', i.period_start at time zone '` + zone + `') as m, i.company_id,
				i.amount - i.discount as value from invoice i where i.status = 'paid')
			select to_char(months.m, 'YYYY-MM'), coalesce(sum(paid.value), 0), count(distinct paid.company_id),
				coalesce(round(sum(paid.value) / nullif(count(distinct paid.company_id), 0), 2), 0)
			from months left join paid on paid.m = months.m group by months.m order by months.m`},
	"plans": {title: "Por plano", ranged: true, totals: true, columns: []column{
		{"plan", "Plano", "text"}, {"price", "Preço", "money"}, {"trialing", "Em teste", "integer"},
		{"paying", "Pagantes", "integer"}, {"readOnly", "Só leitura", "integer"}, {"mrr", "MRR", "money"},
		{"received", "Recebido no período", "money"}},
		query: `select p.name, p.price,
				count(s.company_id) filter (where s.status = 'trialing' and s.last_paid_at is null),
				count(s.company_id) filter (where ` + paying + `),
				count(s.company_id) filter (where s.status = 'read_only'),
				coalesce(sum(` + effectivePrice + `) filter (where ` + paying + `), 0),
				coalesce((select sum(i.paid_amount) from invoice i where i.plan_id = p.id and i.paid_at >= $1 and i.paid_at < $2), 0)
			from plan p left join subscription s on s.plan_id = p.id
			group by p.id order by p.active desc, p.sort_order, p.price, p.name`},
	"partners": {title: "Por parceiro", ranged: true, totals: true, columns: []column{
		{"partner", "Parceiro", "text"}, {"referralCode", "Código", "text"}, {"companies", "Empresas", "integer"},
		{"revenue", "Receita líquida das empresas", "money"}, {"commissions", "Comissões", "money"},
		{"paidOut", "Repassado", "money"}, {"balance", "A pagar (hoje)", "money"}},
		query: `select pp.name, pp.referral_code, (select count(*) from subscription s where s.partner_id = pp.id),
				coalesce((select sum(base) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
				coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.created_at >= $1 and c.created_at < $2), 0),
				coalesce((select sum(amount) from partner_payout o where o.partner_id = pp.id
					and o.paid_at >= ($1::timestamptz at time zone '` + zone + `')::date and o.paid_at < ($2::timestamptz at time zone '` + zone + `')::date), 0),
				coalesce((select sum(amount) from partner_commission c where c.partner_id = pp.id and c.payout_id is null), 0)
			from platform_partner pp order by 5 desc, pp.name`},
	"overdue": {title: "Inadimplência", totals: true, columns: []column{
		{"company", "Empresa", "text"}, {"cnpj", "CNPJ", "text"}, {"invoice", "Fatura", "integer"},
		{"dueAt", "Vencimento", "instant"}, {"days", "Dias em atraso", "integer"}, {"total", "Valor", "money"},
		{"subscriptionStatus", "Assinatura", "text"}},
		query: `select i.company_name, i.company_id, i.number, i.due_at,
				(now() at time zone '` + zone + `')::date - (i.due_at at time zone '` + zone + `')::date, i.total, coalesce(s.status, '')
			from invoice i left join subscription s on s.company_id = i.company_id
			where i.status = 'open' and i.due_at < now() order by i.due_at, i.number`},
	"cancellations": {title: "Cancelamentos", ranged: true, columns: []column{
		{"company", "Empresa", "text"}, {"cnpj", "CNPJ", "text"}, {"at", "Quando", "instant"}, {"kind", "Como", "text"},
		{"lastPaidAt", "Último pagamento", "instant"}},
		query: `select trade_name, company_id, deleted_at, 'Excluída por inatividade',
				(select max(paid_at) from invoice i where i.company_id = d.company_id)
			from company_deletion d where deleted_at >= $1 and deleted_at < $2
			union all
			select c.trade_name, s.company_id, s.updated_at, 'Assinatura cancelada', s.last_paid_at
			from subscription s join company c on c.id = s.company_id
			where s.status = 'canceled' and s.updated_at >= $1 and s.updated_at < $2
			order by 3 desc`},
}

// reportValue is the value of a cell as the JSON answers it
func reportValue(kind string, raw any) any {
	switch v := raw.(type) {
	case nil:
		return nil
	case decimal.Decimal:
		return money(v)
	case time.Time:
		if kind == "date" {
			return core.Date{Time: v}
		}
		return core.Instant(v)
	}
	return raw
}

// cellText is the value of a cell in the CSV: decimals with a comma, dates in São Paulo
func cellText(kind string, value any) string {
	switch v := value.(type) {
	case nil:
		return ""
	case string:
		if kind == "money" || kind == "percent" {
			return strings.Replace(v, ".", ",", 1)
		}
		if kind == "month" && len(v) == 7 {
			return v[5:] + "/" + v[:4]
		}
		return v
	case int64:
		return strconv.FormatInt(v, 10)
	case int32:
		return strconv.FormatInt(int64(v), 10)
	case core.Date:
		return v.Time.Format("02/01/2006")
	}
	if raw, err := json.Marshal(value); err == nil {
		text := strings.Trim(string(raw), `"`)
		if at, err := time.Parse(time.RFC3339Nano, text); err == nil {
			return at.In(core.SaoPaulo).Format("02/01/2006 15:04")
		}
		return text
	}
	return fmt.Sprint(value)
}

// platformReport is GET /v1/platform/reports/{name}?from=YYYY-MM&to=YYYY-MM&format=csv: the
// last 12 months by default, at most 36; format=csv (or Accept: text/csv) answers the CSV
func (h *handlers) platformReport(c fiber.Ctx) error {
	ctx := c.Context()
	if _, err := h.operator(c); err != nil {
		return err
	}
	name := c.Params("name")
	r, ok := reports[name]
	if !ok {
		return core.NotFound()
	}
	to := thisMonth(time.Now())
	if text := c.Query("to"); text != "" {
		if to, ok = monthOf(text); !ok {
			return core.Invalid("to", "Use AAAA-MM.")
		}
	}
	from := to.AddDate(0, -11, 0)
	if text := c.Query("from"); text != "" {
		if from, ok = monthOf(text); !ok {
			return core.Invalid("from", "Use AAAA-MM.")
		}
	}
	if from.After(to) {
		return core.Invalid("from", "O início vem antes do fim.")
	}
	if to.Sub(from) > 36*31*24*time.Hour {
		return core.Invalid("from", "No máximo 36 meses.")
	}
	end := to.AddDate(0, 1, 0)
	var rows [][]any
	if err := h.read(ctx, func(db core.Querier) error {
		var args []any
		if r.ranged {
			args = []any{from, end}
		}
		result, err := db.Query(ctx, r.query, args...)
		if err != nil {
			return core.DBErr(err)
		}
		defer result.Close()
		for result.Next() {
			values, err := result.Values()
			if err != nil {
				return core.DBErr(err)
			}
			rows = append(rows, values)
		}
		return core.DBErr(result.Err())
	}); err != nil {
		return err
	}
	// The cells: the numeric of pgx as decimals
	items := make([]any, 0, len(rows))
	sums := make([]decimal.Decimal, len(r.columns))
	for _, values := range rows {
		row := core.Obj()
		for i, col := range r.columns {
			value := values[i]
			if n, isNumeric := numericOf(value); isNumeric && (col.kind == "money" || col.kind == "percent") {
				value = n
			}
			if col.kind == "integer" {
				value = integerOf(value)
			}
			row.Set(col.key, reportValue(col.kind, value))
			if n, isNumeric := numericOf(value); isNumeric {
				sums[i] = sums[i].Add(n)
			} else if v, isInt := value.(int64); isInt {
				sums[i] = sums[i].Add(decimal.NewFromInt(v))
			}
		}
		items = append(items, row)
	}
	var totals any
	if r.totals {
		t := core.Obj()
		for i, col := range r.columns {
			switch {
			case col.kind == "money" && col.key != "price":
				t.Set(col.key, money(sums[i]))
			case col.kind == "integer" && col.key != "invoice" && col.key != "days":
				t.Set(col.key, sums[i].IntPart())
			default:
				t.Set(col.key, nil)
			}
		}
		totals = t
	}
	if c.Query("format") == "csv" || strings.Contains(c.Get(fiber.HeaderAccept), "text/csv") {
		var out strings.Builder
		out.WriteString("\uFEFF")
		labels := make([]string, len(r.columns))
		for i, col := range r.columns {
			labels[i] = col.label
		}
		core.CSVLine(&out, labels)
		write := func(row *core.Object) {
			cells := make([]string, len(r.columns))
			for i, col := range r.columns {
				value, _ := row.Get(col.key)
				cells[i] = cellText(col.kind, value)
			}
			core.CSVLine(&out, cells)
		}
		for _, item := range items {
			write(item.(*core.Object))
		}
		if t, ok := totals.(*core.Object); ok {
			t.Set(r.columns[0].key, "Total")
			write(t)
		}
		c.Set(fiber.HeaderContentType, "text/csv; charset=utf-8")
		c.Set(fiber.HeaderContentDisposition, `attachment; filename="plataforma-`+name+"-"+core.Today().Format("2006-01-02")+`.csv"`)
		return c.SendString(out.String())
	}
	columns := make([]any, len(r.columns))
	for i, col := range r.columns {
		columns[i] = core.Obj("key", col.key, "label", col.label, "type", col.kind)
	}
	view := core.Obj("name", name, "title", r.title, "columns", columns, "rows", items, "totals", totals)
	if r.ranged {
		view.Set("from", from.Format("2006-01"))
		view.Set("to", to.Format("2006-01"))
	} else {
		view.Set("from", nil)
		view.Set("to", nil)
	}
	return core.OK(c, view)
}

func numericOf(v any) (decimal.Decimal, bool) {
	switch n := v.(type) {
	case decimal.Decimal:
		return n, true
	case interface{ Value() (any, error) }:
		raw, err := n.Value()
		if err != nil || raw == nil {
			return decimal.Zero, false
		}
		d, err := decimal.NewFromString(fmt.Sprint(raw))
		return d, err == nil
	}
	return decimal.Zero, false
}

func integerOf(v any) any {
	switch n := v.(type) {
	case int64:
		return n
	case int32:
		return int64(n)
	case int:
		return int64(n)
	case decimal.Decimal:
		return n.IntPart()
	}
	if d, ok := numericOf(v); ok {
		return d.IntPart()
	}
	return v
}
