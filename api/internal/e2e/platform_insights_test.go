package e2e_test

import (
	"strings"
	"testing"

	"github.com/shopspring/decimal"
)

// num is a number of an answer (a money string or an integer) as a decimal
func num(t *testing.T, node any, path string) decimal.Decimal {
	t.Helper()
	d, err := decimal.NewFromString(s(t, node, path))
	if err != nil {
		t.Fatalf("%s: %v", path, err)
	}
	return d
}

// rowOf is the row of a report whose column key has the value
func rowOf(t *testing.T, report any, key, value string) any {
	t.Helper()
	for _, row := range arr(t, at(report, "rows")) {
		if s(t, row, key) == value {
			return row
		}
	}
	t.Fatalf("no row with %s = %s", key, value)
	return nil
}

// The dashboard and the reports add up what the test does (the database is shared by the tests:
// the dashboard is compared before and after), and the reports go out as CSV (10 §4.2, P6)
func TestThePlatformDashboardAndReportsAddUp(t *testing.T) {
	api := start(t)
	op, _ := api.operator()
	api.get("/v1/platform/dashboard?month=2026-13", op).Invalid("month")
	before := api.get("/v1/platform/dashboard", op).Expect(200)
	month := s(t, before, "month")
	plan := api.plan(op, "Painel "+unique(), "100.00", nil, nil)
	partner := api.post("/v1/platform/partners", M{"name": "Parceira do Painel", "commissionPercent": "10"}, op).Expect(201)
	// A: referred, paid 100.00, then 20.00 refunded
	body := signupBody(email("painel-a"), cnpj(), "Loja Painel A")
	body["referralCode"] = s(t, partner, "referralCode")
	a := sessionOf(t, api.post("/v1/auth/signup", body, nil).Expect(201), s(t, body["user"], "email"))
	api.post("/v1/platform/companies/"+a.CompanyID+"/subscription/plan", M{"planId": plan}, op).Expect(200)
	paid := api.openInvoice(a)
	eq(t, s(t, api.get("/v1/billing/invoices/"+paid, a).Expect(200), "total"), "100.00")
	api.post("/v1/platform/invoices/"+paid+"/mark-paid", M{"note": "Pix"}, op).Expect(200)
	api.post("/v1/platform/invoices/"+paid+"/refund", M{"amount": "20.00", "reason": "Ajuste"}, op).Expect(200)
	// B: half price, its invoice 3 days overdue
	b := api.signup("Loja Painel B")
	api.post("/v1/platform/companies/"+b.CompanyID+"/subscription/plan", M{"planId": plan}, op).Expect(200)
	api.put("/v1/platform/companies/"+b.CompanyID+"/subscription/discount", M{"percent": "50", "months": 3}, op).Expect(200)
	late := api.openInvoice(b)
	exec(t, "", "update public.invoice set due_at = now() - interval '3 days 1 hour' where id = $1", late)
	exec(t, "", "update public.subscription set status = 'past_due' where company_id = $1", b.CompanyID)
	// C: in its trial; D: deleted by the retention
	api.signup("Loja Painel C")
	deleted := cnpj()
	exec(t, "", `insert into public.company_deletion (company_id, deleted_at, trade_name, users_left, files_deleted)
		values ($1, now(), 'Loja Excluída', 0, 0)`, deleted)

	after := api.get("/v1/platform/dashboard", op).Expect(200)
	eq(t, s(t, after, "month"), month)
	delta := func(path string) string {
		return num(t, after, path).Sub(num(t, before, path)).StringFixed(2)
	}
	eq(t, delta("companies.total"), "3.00")
	// A paid ahead in its trial: still trialing, but paying
	eq(t, delta("companies.trialing"), "2.00")
	eq(t, delta("companies.active"), "0.00")
	eq(t, delta("companies.pastDue"), "1.00")
	eq(t, delta("mrr"), "150.00")
	eq(t, delta("payingCompanies"), "2.00")
	eq(t, delta("revenue.received"), "100.00")
	eq(t, delta("revenue.refunded"), "20.00")
	eq(t, delta("revenue.net"), "80.00")
	eq(t, delta("revenue.commissions"), "8.00")
	eq(t, delta("signups"), "3.00")
	eq(t, delta("cancellations"), "1.00")
	eq(t, delta("overdue.companies"), "1.00")
	eq(t, delta("overdue.amount"), "50.00")

	// The reports
	api.get("/v1/platform/reports/nenhum", op).Problem(404, "not_found")
	api.get("/v1/platform/reports/revenue?from=2026-1", op).Invalid("from")
	api.get("/v1/platform/reports/revenue?from=2026-06&to=2026-01", op).Invalid("from")
	api.get("/v1/platform/reports/revenue?from=2020-01&to=2026-01", op).Invalid("from")
	plans := api.get("/v1/platform/reports/plans", op).Expect(200)
	row := rowOf(t, plans, "plan", s(t, find(t, api.get("/v1/platform/plans", op).Expect(200), "id", plan), "name"))
	eq(t, s(t, row, "paying"), "2")
	eq(t, s(t, row, "trialing"), "0")
	eq(t, s(t, row, "mrr"), "150.00")
	eq(t, s(t, row, "received"), "100.00")
	truth(t, at(plans, "totals") != nil, "totals")
	partners := api.get("/v1/platform/reports/partners", op).Expect(200)
	row = rowOf(t, partners, "partner", "Parceira do Painel")
	eq(t, s(t, row, "companies"), "1")
	eq(t, s(t, row, "revenue"), "80.00")
	eq(t, s(t, row, "commissions"), "8.00")
	eq(t, s(t, row, "balance"), "8.00")
	eq(t, s(t, row, "paidOut"), "0.00")
	overdue := api.get("/v1/platform/reports/overdue", op).Expect(200)
	row = rowOf(t, overdue, "cnpj", b.CompanyID)
	eq(t, s(t, row, "total"), "50.00")
	eq(t, s(t, row, "days"), "3")
	eq(t, s(t, row, "subscriptionStatus"), "past_due")
	eqJSON(t, at(overdue, "from"), "null")
	cancellations := api.get("/v1/platform/reports/cancellations", op).Expect(200)
	eq(t, s(t, rowOf(t, cancellations, "cnpj", deleted), "kind"), "Excluída por inatividade")
	revenue := api.get("/v1/platform/reports/revenue?from="+month+"&to="+month, op).Expect(200)
	eq(t, len(arr(t, at(revenue, "rows"))), 1)
	eq(t, s(t, revenue, "rows[0].month"), month)
	truth(t, num(t, revenue, "rows[0].received").GreaterThanOrEqual(decimal.NewFromInt(100)), "received")
	twelve := api.get("/v1/platform/reports/mrr", op).Expect(200)
	eq(t, len(arr(t, at(twelve, "rows"))), 12)
	eq(t, s(t, twelve, "to"), month)
	// As CSV: pt-BR decimals, the total line
	csv := api.send("GET", "/v1/platform/reports/plans?format=csv", nil, op.Access)
	eq(t, csv.Status, 200)
	truth(t, strings.HasPrefix(csv.Header.Get("Content-Type"), "text/csv"), "csv")
	text := csv.Text()
	truth(t, strings.Contains(text, "Plano;Preço;Em teste;Pagantes;Só leitura;MRR;Recebido no período"), text)
	truth(t, strings.Contains(text, ";100,00;0;2;0;150,00;100,00\r\n"), text)
	truth(t, strings.Contains(text, "\r\nTotal;"), text)
	// Only the operators
	portal := api.partnerSession(op, s(t, partner, "id"), email("painel"))
	api.get("/v1/platform/dashboard", portal).Problem(403, "forbidden")
	api.get("/v1/platform/reports/plans", portal).Problem(403, "forbidden")
}
