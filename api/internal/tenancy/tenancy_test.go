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
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	embeddedpostgres "github.com/fergusstrange/embedded-postgres"
	"github.com/gofiber/fiber/v3"
	"github.com/gofiber/fiber/v3/middleware/adaptor"
	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgxpool"

	"decisao/internal/core"
	"decisao/internal/sales"
	"decisao/internal/server"
	"decisao/internal/tenancy"
	"decisao/internal/testdb"
)

// The rows of each company and the retention of the inactive ones, on an embedded
// PostgreSQL (the binaries cached in ~/.cache/embedded-postgres-go): the API as the role of
// production (internal/testdb), the SQL of the tests as the superuser (admin)

var (
	app      *core.App
	fiberAPI *fiber.App
	api      http.Handler
	admin    *pgxpool.Pool
)

func freePort() uint32 {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		panic(err)
	}
	defer l.Close()
	return uint32(l.Addr().(*net.TCPAddr).Port)
}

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

func TestMain(m *testing.M) {
	dir, err := os.MkdirTemp("", "decisao-tenancy-")
	if err != nil {
		panic(err)
	}
	home, _ := os.UserHomeDir()
	port := freePort()
	pg := embeddedpostgres.NewDatabase(embeddedpostgres.DefaultConfig().
		Version(embeddedpostgres.PostgresVersion("18.6.0")).
		Port(port).
		CachePath(filepath.Join(home, ".cache", "embedded-postgres-go") + "/").
		RuntimePath(filepath.Join(dir, "runtime")).
		DataPath(filepath.Join(dir, "data")).
		BinariesPath(filepath.Join(dir, "bin")).
		Logger(nil))
	if err := pg.Start(); err != nil {
		panic(err)
	}
	private, public := keys(dir)
	ctx := context.Background()
	superuser := fmt.Sprintf("postgres://postgres:postgres@localhost:%d/postgres", port)
	_, appURL, err := testdb.Prepare(ctx, superuser, "decisao_tenancy")
	if err != nil {
		panic(err)
	}
	if admin, err = pgxpool.New(ctx, fmt.Sprintf("postgres://postgres:postgres@localhost:%d/decisao_tenancy", port)); err != nil {
		panic(err)
	}
	env := map[string]string{
		"DATABASE_URL":             appURL,
		"JWT_PRIVATE_KEY_LOCATION": private,
		"JWT_PUBLIC_KEY_LOCATION":  public,
		"STORAGE_BACKEND":          "memory",
		"MAIL_MOCK":                "true",
		"JOBS_ENABLED":             "false",
	}
	settings, err := core.SettingsFrom(func(k string) string { return env[k] })
	if err != nil {
		panic(err)
	}
	db, err := core.Connect(ctx, settings)
	if err != nil {
		panic(err)
	}
	if app, err = server.Build(settings, db); err != nil {
		panic(err)
	}
	if err := server.Sync(ctx, app); err != nil {
		panic(err)
	}
	fiberAPI = server.App(app)
	api = adaptor.FiberApp(fiberAPI)
	code := m.Run()
	db.Pool.Close()
	admin.Close()
	pg.Stop()
	os.RemoveAll(dir)
	os.Exit(code)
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

// scalar and exec run the SQL as the superuser: every company, the global tables
func scalar[T any](t *testing.T, sql string, args ...any) T {
	t.Helper()
	var v T
	if err := admin.QueryRow(context.Background(), sql, args...).Scan(&v); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	return v
}

func exec(t *testing.T, sql string, args ...any) {
	t.Helper()
	if _, err := admin.Exec(context.Background(), sql, args...); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
}

// in runs fn as the API: its role (granted the rows only). The company of the SQL is named
// by its tenant_id, in the query itself (there is no row level security)
func in(t *testing.T, company string, fn func(tx pgx.Tx) error) {
	t.Helper()
	ctx := context.Background()
	err := pgx.BeginFunc(ctx, admin, func(tx pgx.Tx) error {
		if _, err := tx.Exec(ctx, "set local role "+testdb.App); err != nil {
			return err
		}
		return fn(tx)
	})
	if err != nil {
		t.Fatal(err)
	}
}

func scalarIn[T any](t *testing.T, company, sql string, args ...any) T {
	t.Helper()
	var v T
	in(t, company, func(tx pgx.Tx) error { return tx.QueryRow(context.Background(), sql, args...).Scan(&v) })
	return v
}

func execIn(t *testing.T, company, sql string, args ...any) {
	t.Helper()
	in(t, company, func(tx pgx.Tx) error { _, err := tx.Exec(context.Background(), sql, args...); return err })
}

// rowsOf counts the rows of the company in its tables
func rowsOf(t *testing.T, c company) int64 {
	return scalar[int64](t, `select (select count(*) from role where tenant_id = $1) + (select count(*) from store where tenant_id = $1)
		+ (select count(*) from warehouse where tenant_id = $1) + (select count(*) from audit_record where tenant_id = $1)
		+ (select count(*) from membership where tenant_id = $1) + (select count(*) from document_sequence where tenant_id = $1)`, c.id)
}

// companyExists: the company and its rows
func companyExists(t *testing.T, c company) bool {
	return scalar[bool](t, "select exists (select 1 from public.company where id = $1)", c.id) && rowsOf(t, c) > 0
}

func TestTheSignupSeedsTheRowsOfTheCompany(t *testing.T) {
	c := signup(t, "Loja Semeada")
	if !companyExists(t, c) {
		t.Fatal("no rows")
	}
	if n := scalarIn[int64](t, c.id, "select count(*) from role where tenant_id = $1 and is_system", c.id); n != 7 {
		t.Fatalf("%d system roles", n)
	}
	// Another company has its own seed: the same codes, other ids
	other := signup(t, "Loja Vizinha")
	if n := scalarIn[int64](t, other.id, "select count(*) from role where tenant_id = $1 and is_system", other.id); n != 7 {
		t.Fatalf("%d system roles of another company", n)
	}
	if n := scalar[int64](t, `select count(*) from role a join role b on b.id = a.id
		where a.tenant_id = $1 and b.tenant_id = $2`, c.id, other.id); n != 0 {
		t.Fatalf("%d roles of a company in another", n)
	}
	if scalar[*time.Time](t, "select last_access_at from public.company where id = $1", c.id) == nil {
		t.Fatal("no last access")
	}
}

func TestSyncingAgainChangesNothing(t *testing.T) {
	c := signup(t, "Loja Sincronizada")
	if err := server.Sync(context.Background(), app); err != nil {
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
	if warnings(t, c) != 2 || warned(t, c) != 2 || !companyExists(t, c) {
		t.Fatalf("warnings %d, e-mails %d", warnings(t, c), warned(t, c))
	}
	// Day 91: deleted, every row of it, memberships, sessions, files and all; the user stays
	_, deleted, err := tenancy.Retain(ctx, app, later.Add(7*24*time.Hour))
	if err != nil {
		t.Fatal(err)
	}
	if deleted < 1 || rowsOf(t, c) != 0 {
		t.Fatalf("deleted %d, rows left %d", deleted, rowsOf(t, c))
	}
	if scalar[bool](t, "select exists (select 1 from public.company where id = $1)", c.id) {
		t.Fatal("the company stayed")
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
	if warnings(t, c) != 0 || !companyExists(t, c) {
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
	if warnings(t, c) != 1 || !companyExists(t, c) {
		t.Fatalf("warnings %d", warnings(t, c))
	}
	// The second warning a week after the first, the deletion a week after that
	tenancy.Retain(ctx, app, now.Add(7*24*time.Hour))
	if warnings(t, c) != 2 || !companyExists(t, c) {
		t.Fatalf("warnings %d", warnings(t, c))
	}
	tenancy.Retain(ctx, app, now.Add(14*24*time.Hour))
	if companyExists(t, c) {
		t.Fatal("kept after both warnings")
	}
}

// The quotes past their validity expire in every company (sales.ExpireQuotes)
func TestQuotesPastTheirValidityExpire(t *testing.T) {
	ctx := context.Background()
	companies := []string{}
	for _, name := range []string{"Loja Orçamento A", "Loja Orçamento B"} {
		company := signup(t, name).id
		store := scalarIn[uuid.UUID](t, company, "select id from store where tenant_id = $1 order by id limit 1", company)
		warehouse := scalarIn[uuid.UUID](t, company, "select id from warehouse where tenant_id = $1 and store_id = $2 limit 1", company, store)
		for n, valid := range []string{"2026-01-16", "2999-01-01"} {
			execIn(t, company, `insert into sales_order (tenant_id, id, number, code, status, store_id, warehouse_id, issue_date, valid_until)
				values ($1, $2, $3, $4, 'quote', $5, $6, '2026-01-01', $7)`,
				company, uuid.New(), n+1, fmt.Sprintf("PV-%06d", n+1), store, warehouse, valid)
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
		if n := scalarIn[int64](t, company, "select count(*) from sales_order where tenant_id = $1 and status = 'expired'", company); n != 1 {
			t.Fatalf("%d expired in %s", n, company)
		}
		if n := scalarIn[int64](t, company, "select count(*) from sales_order where tenant_id = $1 and status = 'quote'", company); n != 1 {
			t.Fatalf("%d quotes left in %s", n, company)
		}
	}
}

func TestTheSearchIgnoresCaseAndAccents(t *testing.T) {
	c := signup(t, "Loja Busca")
	for _, name := range []string{"João da Silva", "Promoção 50% Off", "Maria Souza"} {
		execIn(t, c.id, "insert into partner (tenant_id, id, person_type, name) values ($1, $2, 'individual', $3)",
			c.id, uuid.New(), name)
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
