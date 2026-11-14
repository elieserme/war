package tenancy_test

import (
	"context"
	"fmt"
	"math/rand/v2"
	"net/http/httptest"
	"regexp"
	"slices"
	"strings"
	"testing"

	"decisao/internal/core"
	"decisao/internal/demo"
)

// The demonstration company (seed-demo, 08 §4): its rows, by its tenant_id
func TestTheDemoCompanyHas90DaysOfOperation(t *testing.T) {
	if testing.Short() {
		t.Skip("the seed makes a whole company")
	}
	server := httptest.NewServer(api)
	defer server.Close()
	core.Held.Store(true)
	defer core.Held.Store(false)
	company := demo.CNPJ(fmt.Sprintf("DEMOT%d0001", 100+rand.IntN(900)))
	options := demo.Defaults()
	options.CNPJ, options.Password = company, "Demo-Teste-2026"
	ctx := context.Background()
	outcome, err := demo.Run(ctx, server.URL, app.DB, options, false)
	if err != nil {
		t.Fatal(err)
	}
	if outcome.CompanyID != company {
		t.Fatal(outcome.CompanyID)
	}
	var roles []string
	for _, u := range outcome.Users {
		roles = append(roles, u.Role)
	}
	slices.Sort(roles)
	if strings.Join(roles, ",") != "admin,finance,manager,owner,seller,stock_keeper,technician" {
		t.Fatal(roles)
	}
	for name, want := range map[string]int64{"salesOrders": 200, "products": 150, "services": 20, "purchaseOrders": 15,
		"serviceOrders": 40, "customers": 30, "suppliers": 8} {
		if got := outcome.Counts[name]; got != want {
			t.Errorf("%s: %d, want %d", name, got, want)
		}
	}
	// "from @table" is the table of the company
	count := func(sql string) int64 {
		return scalar[int64](t, ofCompany(sql), company)
	}
	if got := count("select count(*) from @warehouse"); got != 3 {
		t.Error("warehouses", got)
	}

	// Every user signs in with the password; none of their e-mails waits to be sent
	for _, u := range outcome.Users {
		if code, _ := call(t, "POST", "/v1/auth/signin", map[string]any{"email": u.Email, "password": "Demo-Teste-2026"}, ""); code != 200 {
			t.Error("signin", u.Email, code)
		}
	}
	if got := scalar[int64](t, "select count(*) from public.email_outbox where company_id = $1", company); got != 0 {
		t.Error("e-mails", got)
	}

	// The operation spreads over the last 90 days, never in the future
	today := "(now() at time zone 'America/Sao_Paulo')::date"
	if got := count("select count(distinct issue_date) from @sales_order"); got <= 60 {
		t.Error("sale days", got)
	}
	for _, sql := range []string{
		"select count(*) from @sales_order where issue_date < " + today + " - 91 or completed_at > now()",
		"select count(*) from @stock_movement where occurred_at > now()",
		"select count(*) from @financial_transaction where transaction_date > " + today,
		// Each cash session was closed; no stock went below zero
		"select count(*) from @cash_session where status <> 'closed'",
		"select count(*) from @stock_balance where quantity < 0",
	} {
		if got := count(sql); got != 0 {
			t.Error(sql, got)
		}
	}
	if got := count("select count(*) from @sales_order where issue_date < " + today + " - 60"); got <= 30 {
		t.Error("old sales", got)
	}
	// Some receivables and payables are open; the service orders went to several statuses
	if got := count("select count(*) from @financial_installment where status = 'open'"); got == 0 {
		t.Error("no open installment")
	}
	if got := count("select count(distinct status) from @service_order"); got < 4 {
		t.Error("service order statuses", got, outcome.Counts, scalar[string](t, "select string_agg(status || '=' || n, ',') from (select status, count(*) n from service_order where tenant_id = $1 group by 1) s", company))
	}

	// The same company is not made twice
	if _, err := demo.Run(ctx, server.URL, app.DB, options, false); err == nil || !strings.Contains(err.Error(), "already registered") {
		t.Fatal(err)
	}
}

var companyTable = regexp.MustCompile(`from @(\w+)( where)?`)

// ofCompany makes "from @table [where]" the rows of the company ($1) of the table
func ofCompany(sql string) string {
	return companyTable.ReplaceAllStringFunc(sql, func(m string) string {
		parts := companyTable.FindStringSubmatch(m)
		if parts[2] != "" {
			return "from " + parts[1] + " where tenant_id = $1 and"
		}
		return "from " + parts[1] + " where tenant_id = $1"
	})
}
