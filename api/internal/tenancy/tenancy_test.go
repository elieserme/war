package tenancy_test

import (
	"bytes"
	"context"
	"crypto/rand"
	"crypto/rsa"
	"crypto/x509"
	"encoding/json"
	"encoding/pem"
	"fmt"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gofiber/fiber/v3"
	"github.com/gofiber/fiber/v3/middleware/adaptor"
	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/sales"
	"decisao/internal/server"
	"decisao/internal/tenancy"
	"decisao/internal/testguard"
	"decisao/internal/testpg"
)

// The rows of each company and the retention of the inactive ones, on an embedded
// PostgreSQL (internal/testpg)

var (
	app      *core.App
	fiberApp *fiber.App
	// The API in process, by fiber's net/http adaptor
	api http.Handler
)

func keys(dir string) (string, string) {
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		panic(err)
	}
	private, _ := x509.MarshalPKCS8PrivateKey(key)
	public, _ := x509.MarshalPKIXPublicKey(&key.PublicKey)
	privatePath, publicPath := filepath.Join(dir, "private.pem"), filepath.Join(dir, "public.pem")
	os.WriteFile(privatePath, pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: private}), 0o600)
	os.WriteFile(publicPath, pem.EncodeToMemory(&pem.Block{Type: "PUBLIC KEY", Bytes: public}), 0o600)
	return privatePath, publicPath
}

// The statements of the run without their filters by tenant_id (core.TenantGuard)
var unscoped testguard.Statements

func TestMain(m *testing.M) {
	dir, err := os.MkdirTemp("", "decisao-tenancy-")
	if err != nil {
		panic(err)
	}
	databaseURL, stopPostgres, err := testpg.Start(dir, map[string]string{"fsync": "off",
		"synchronous_commit": "off", "full_page_writes": "off"})
	if err != nil {
		panic(err)
	}
	private, public := keys(dir)
	env := map[string]string{
		"DATABASE_URL":             databaseURL,
		"JWT_PRIVATE_KEY_LOCATION": private,
		"JWT_PUBLIC_KEY_LOCATION":  public,
		"STORAGE_BACKEND":          "memory",
		"MAIL_MOCK":                "true",
		"JOBS_ENABLED":             "false",
	}
	core.TenantGuard = unscoped.Add
	settings, err := core.SettingsFrom(func(k string) string { return env[k] })
	if err != nil {
		panic(err)
	}
	ctx := context.Background()
	db, err := core.Connect(ctx, settings)
	if err != nil {
		panic(err)
	}
	if app, err = server.Build(settings, db); err != nil {
		panic(err)
	}
	if err := server.Migrate(ctx, app); err != nil {
		panic(err)
	}
	fiberApp = server.Fiber(app)
	api = adaptor.FiberApp(fiberApp)
	code := m.Run()
	db.Pool.Close()
	stopPostgres()
	os.RemoveAll(dir)
	os.Exit(unscoped.Report(code))
}

func call(t *testing.T, method, path string, body any, token string) (int, map[string]any) {
	t.Helper()
	var reader *bytes.Reader
	if body != nil {
		data, _ := json.Marshal(body)
		reader = bytes.NewReader(data)
	} else {
		reader = bytes.NewReader(nil)
	}
	request := httptest.NewRequest(method, path, reader)
	request.Header.Set("Content-Type", "application/json")
	if token != "" {
		request.Header.Set("Authorization", "Bearer "+token)
	}
	recorder := httptest.NewRecorder()
	api.ServeHTTP(recorder, request)
	var out map[string]any
	json.Unmarshal(recorder.Body.Bytes(), &out)
	return recorder.Code, out
}

// cnpj is a valid alphanumeric CNPJ no other test uses
func cnpj() string {
	value := "1" + strings.ToUpper(uuid.NewString()[:6]) + "00001"
	for range 2 {
		weight, total := len(value)-7, 0
		for _, c := range value {
			total += (int(c) - 48) * weight
			if weight == 2 {
				weight = 9
			} else {
				weight--
			}
		}
		rest := total % 11
		if rest < 2 {
			value += "0"
		} else {
			value += fmt.Sprint(11 - rest)
		}
	}
	return value
}

type company struct{ id, email, token string }

func signup(t *testing.T, name string) company {
	t.Helper()
	email := fmt.Sprintf("dona+%s@e2e.test", uuid.NewString()[:8])
	status, body := call(t, "POST", "/v1/auth/signup", map[string]any{
		"user":    map[string]any{"name": "Dona " + name, "email": email, "password": "Senha@E2e2026", "acceptTerms": true},
		"company": map[string]any{"cnpj": cnpj(), "legalName": name + " LTDA", "tradeName": name},
	}, "")
	if status != 201 {
		t.Fatalf("signup: %d %v", status, body)
	}
	return company{id: body["company"].(map[string]any)["id"].(string), email: email, token: body["accessToken"].(string)}
}

func scalar[T any](t *testing.T, sql string, args ...any) T {
	t.Helper()
	var v T
	if err := app.DB.Pool.QueryRow(context.Background(), sql, args...).Scan(&v); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	return v
}

func exec(t *testing.T, sql string, args ...any) {
	t.Helper()
	if _, err := app.DB.Pool.Exec(context.Background(), sql, args...); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
}

// kept is the company still there, with its rows
func kept(t *testing.T, c company) bool {
	return scalar[bool](t, "select exists (select 1 from public.company where id = $1)", c.id)
}

func TestTheSignupSeedsTheRowsOfTheCompany(t *testing.T) {
	c := signup(t, "Loja Semente")
	if n := scalar[int64](t, "select count(*) from role where tenant_id = $1 and is_system", c.id); n != 7 {
		t.Fatalf("%d system roles", n)
	}
	// No schema of its own: the company tables are shared, by tenant_id
	if scalar[bool](t, "select exists (select 1 from pg_namespace where left(nspname, 2) = 't_')") {
		t.Fatal("a schema of a company")
	}
	if scalar[*time.Time](t, "select last_access_at from public.company where id = $1", c.id) == nil {
		t.Fatal("no last access")
	}
}

func TestMigratingAgainChangesNothing(t *testing.T) {
	c := signup(t, "Loja Migrada")
	if err := server.Migrate(context.Background(), app); err != nil {
		t.Fatal(err)
	}
	if status, _ := call(t, "GET", "/v1/units", nil, c.token); status != 200 {
		t.Fatalf("units: %d", status)
	}
}

// idle sets the last access of the company days ago
func idle(t *testing.T, c company, days int) {
	exec(t, "update public.company set last_access_at = now() - make_interval(days => $1) where id = $2", days, c.id)
}

func warnings(t *testing.T, c company) int16 {
	return scalar[int16](t, "select inactivity_warnings from public.company where id = $1", c.id)
}

func warned(t *testing.T, c company) int64 {
	return scalar[int64](t, "select count(*) from public.email_outbox where to_email = $1 and template = 'company_inactive'", c.email)
}

func TestAnInactiveCompanyIsWarnedTwiceThenDeleted(t *testing.T) {
	ctx := context.Background()
	c := signup(t, "Loja Parada")
	app.Images.Storage.Put(ctx, c.id+"/products/x.png", []byte("x"), "image/png", "")
	user := scalar[uuid.UUID](t, "select id from public.custom_user where email = $1", c.email)
	idle(t, c, 77)
	now := core.Now()
	// Day 77: the first warning, to the owner
	if _, _, err := tenancy.Retain(ctx, app, now); err != nil {
		t.Fatal(err)
	}
	if warnings(t, c) != 1 || warned(t, c) != 1 {
		t.Fatalf("warnings %d, e-mails %d", warnings(t, c), warned(t, c))
	}
	payload := scalar[string](t, "select payload::text from public.email_outbox where to_email = $1 and template = 'company_inactive'", c.email)
	if !strings.Contains(payload, `"days": "14"`) && !strings.Contains(payload, `"days":"14"`) {
		t.Fatalf("payload %s", payload)
	}
	if _, err := core.Render("company_inactive", c.email, map[string]string{"company": "X", "days": "14"}); err != nil {
		t.Fatal(err)
	}
	// The same day again: nothing new
	tenancy.Retain(ctx, app, now)
	if warnings(t, c) != 1 || warned(t, c) != 1 {
		t.Fatal("warned twice in a day")
	}
	// A week later: the second warning; never deleted before it
	later := now.Add(7 * 24 * time.Hour)
	tenancy.Retain(ctx, app, later)
	if warnings(t, c) != 2 || warned(t, c) != 2 || !kept(t, c) {
		t.Fatalf("warnings %d, e-mails %d", warnings(t, c), warned(t, c))
	}
	// Day 91: deleted, its rows, memberships, sessions, files and all; the user stays
	_, deleted, err := tenancy.Retain(ctx, app, later.Add(7*24*time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	if deleted < 1 || kept(t, c) {
		t.Fatalf("deleted %d, kept %v", deleted, kept(t, c))
	}
	// Its rows went with it, by the cascades of tenant_id
	for _, table := range []string{"role", "membership", "store", "warehouse", "unit", "audit_revision"} {
		if n := scalar[int64](t, "select count(*) from "+table+" where tenant_id = $1", c.id); n != 0 {
			t.Fatalf("%d rows in %s", n, table)
		}
	}
	for _, table := range []string{"user_company", "refresh_token", "invitation"} {
		if n := scalar[int64](t, "select count(*) from public."+table+" where company_id = $1", c.id); n != 0 {
			t.Fatalf("%d rows in %s", n, table)
		}
	}
	if !scalar[bool](t, "select exists (select 1 from public.custom_user where id = $1)", user) {
		t.Fatal("the user was deleted")
	}
	if files := scalar[int32](t, "select files_deleted from public.company_deletion where company_id = $1", c.id); files != 1 {
		t.Fatalf("%d files deleted", files)
	}
	if _, found, _ := app.Images.Storage.Read(ctx, c.id+"/products/x.png"); found {
		t.Fatal("the file stayed")
	}
	// Its token no longer opens anything, and its owner may sign up a company again
	if status, _ := call(t, "GET", "/v1/units", nil, c.token); status != 403 {
		t.Fatalf("units after the deletion: %d", status)
	}
	status, body := call(t, "POST", "/v1/auth/signin", map[string]any{"email": c.email, "password": "Senha@E2e2026"}, "")
	if status != 403 || body["code"] != "membership_inactive" {
		t.Fatalf("signin: %d %v", status, body)
	}
}

func TestASigninCancelsTheCountdown(t *testing.T) {
	ctx := context.Background()
	c := signup(t, "Loja Voltou")
	idle(t, c, 84)
	now := core.Now()
	tenancy.Retain(ctx, app, now)
	if warnings(t, c) != 1 {
		t.Fatalf("warnings %d", warnings(t, c))
	}
	status, _ := call(t, "POST", "/v1/auth/signin", map[string]any{"email": c.email, "password": "Senha@E2e2026"}, "")
	if status != 200 {
		t.Fatalf("signin: %d", status)
	}
	if warnings(t, c) != 0 {
		t.Fatal("the warnings stayed")
	}
	// Even two weeks later (still well within 90 days of the signin) nothing happens
	tenancy.Retain(ctx, app, now.Add(14*24*time.Hour))
	if warnings(t, c) != 0 || !kept(t, c) {
		t.Fatal("warned after the signin")
	}
}

func TestARefreshCountsAsAnAccess(t *testing.T) {
	c := signup(t, "Loja Renovada")
	status, body := call(t, "POST", "/v1/auth/signin", map[string]any{"email": c.email, "password": "Senha@E2e2026"}, "")
	if status != 200 {
		t.Fatalf("signin: %d", status)
	}
	idle(t, c, 80)
	status, _ = call(t, "POST", "/v1/auth/refresh", map[string]any{"refreshToken": body["refreshToken"]}, "")
	if status != 200 {
		t.Fatalf("refresh: %d", status)
	}
	last := scalar[time.Time](t, "select last_access_at from public.company where id = $1", c.id)
	if time.Since(last) > time.Minute {
		t.Fatalf("last access %v", last)
	}
}

func TestAWarnedCompanyWithoutTheSecondWarningIsKept(t *testing.T) {
	ctx := context.Background()
	c := signup(t, "Loja Atrasada")
	// The job was down: the company is past 90 days with one warning only
	idle(t, c, 120)
	now := core.Now()
	tenancy.Retain(ctx, app, now)
	tenancy.Retain(ctx, app, now.Add(time.Hour))
	if warnings(t, c) != 1 || !kept(t, c) {
		t.Fatalf("warnings %d", warnings(t, c))
	}
	// The second warning a week after the first, the deletion a week after that
	tenancy.Retain(ctx, app, now.Add(7*24*time.Hour))
	if warnings(t, c) != 2 || !kept(t, c) {
		t.Fatalf("warnings %d", warnings(t, c))
	}
	tenancy.Retain(ctx, app, now.Add(14*24*time.Hour))
	if kept(t, c) {
		t.Fatal("kept after both warnings")
	}
}

// The quotes past their validity expire in every company (sales.ExpireQuotes)
func TestQuotesPastTheirValidityExpire(t *testing.T) {
	ctx := context.Background()
	companies := []string{}
	for _, name := range []string{"Loja Orçamento A", "Loja Orçamento B"} {
		company := signup(t, name).id
		store := scalar[uuid.UUID](t, "select id from store where tenant_id = $1 order by id limit 1", company)
		warehouse := scalar[uuid.UUID](t, "select id from warehouse where tenant_id = $1 and store_id = $2 limit 1", company, store)
		for n, valid := range []string{"2026-01-16", "2999-01-01"} {
			exec(t, `insert into sales_order (tenant_id, id, number, code, status, store_id, warehouse_id, issue_date, valid_until)
				values ($7, $1, $2, $3, 'quote', $4, $5, '2026-01-01', $6)`,
				uuid.New(), n+1, fmt.Sprintf("PV-%06d", n+1), store, warehouse, valid, company)
		}
		companies = append(companies, company)
	}
	expired, err := sales.ExpireQuotes(ctx, app.DB)
	if err != nil {
		t.Fatal(err)
	}
	if expired < 2 {
		t.Fatalf("%d expired", expired)
	}
	for _, company := range companies {
		if n := scalar[int64](t, "select count(*) from sales_order where tenant_id = $1 and status = 'expired'", company); n != 1 {
			t.Fatalf("%d expired in %s", n, company)
		}
		if n := scalar[int64](t, "select count(*) from sales_order where tenant_id = $1 and status = 'quote'", company); n != 1 {
			t.Fatalf("%d quotes left in %s", n, company)
		}
	}
}

func TestTheSearchIgnoresCaseAndAccents(t *testing.T) {
	c := signup(t, "Loja Busca")
	for _, name := range []string{"João da Silva", "Promoção 50% Off", "Maria Souza"} {
		exec(t, "insert into partner (tenant_id, id, person_type, name) values ($3, $1, 'individual', $2)", uuid.New(), name, c.id)
	}
	names := func(q string) []string {
		t.Helper()
		request := httptest.NewRequest("GET", "/v1/partners?"+url.Values{"q": {q}}.Encode(), nil)
		request.Header.Set("Authorization", "Bearer "+c.token)
		recorder := httptest.NewRecorder()
		api.ServeHTTP(recorder, request)
		if recorder.Code != 200 {
			t.Fatalf("q=%s: %d %s", q, recorder.Code, recorder.Body.String())
		}
		var rows []struct{ Name string }
		json.Unmarshal(recorder.Body.Bytes(), &rows)
		out := []string{}
		for _, row := range rows {
			out = append(out, row.Name)
		}
		return out
	}
	for _, q := range []string{"joao", "JOÃO", "Joáo", "silva"} {
		if got := names(q); len(got) != 1 || got[0] != "João da Silva" {
			t.Fatalf("q=%s: %v", q, got)
		}
	}
	// The wildcards of LIKE are text: "50%" is the text, "%" alone does not match all
	if got := names("50%"); len(got) != 1 || got[0] != "Promoção 50% Off" {
		t.Fatalf("q=50%%: %v", got)
	}
	if got := names("o_f"); len(got) != 0 {
		t.Fatalf("q=o_f: %v", got)
	}
}

// A company that paid in the last 90 days is never warned nor deleted, even without accesses
func TestACompanyThatPaysIsKeptWithoutAccesses(t *testing.T) {
	ctx := context.Background()
	c := signup(t, "Loja Pagante")
	idle(t, c, 120)
	exec(t, "update public.subscription set status = 'active', last_paid_at = now() - interval '30 days' where company_id = $1", c.id)
	now := core.Now()
	for _, at := range []time.Time{now, now.Add(7 * 24 * time.Hour), now.Add(14 * 24 * time.Hour)} {
		if _, _, err := tenancy.Retain(ctx, app, at); err != nil {
			t.Fatal(err)
		}
	}
	if warnings(t, c) != 0 || !kept(t, c) {
		t.Fatalf("warnings %d, kept %v", warnings(t, c), kept(t, c))
	}
	// Nor by a call straight to the deletion
	exec(t, "update public.company set inactivity_warnings = 2 where id = $1", c.id)
	if err := tenancy.DeleteCompany(ctx, app, c.id, now.Add(30*24*time.Hour)); err != nil || !kept(t, c) {
		t.Fatal("deleted", err)
	}
}
