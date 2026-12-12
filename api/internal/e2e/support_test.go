package e2e_test

// What the API tests share: one PostgreSQL for the run (embedded, internal/testpg, or the one
// of TEST_DATABASE_ADMIN_URL), a role that is not a superuser
// for the API, and per test the API on a real HTTP server with its own pool, the stubs of
// BrasilAPI, ViaCEP and IBGE, unique companies and e-mails, and the links the API e-mails
// (read from email_outbox, as the jobs are off).

import (
	"bytes"
	"context"
	"crypto/rand"
	"crypto/rsa"
	"crypto/x509"
	"encoding/json"
	"encoding/pem"
	"fmt"
	"image"
	"image/color"
	"image/png"
	"io"
	"mime/multipart"
	"net/http"
	"net/http/httptest"
	"net/url"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"sync/atomic"
	"testing"

	"github.com/google/uuid"
	"github.com/jackc/pgx/v5"
	"github.com/jackc/pgx/v5/pgxpool"

	"decisao/db"
	"decisao/internal/core"
	"decisao/internal/docs"
	"decisao/internal/server"
	"decisao/internal/testcontract"
	"decisao/internal/testguard"
	"decisao/internal/testpg"
)

const password = "Senha@E2e2026"

var shared struct {
	// The database of the run as the API connects to it (not a superuser)
	appURL string
	// A superuser pool on the same database
	admin           *pgxpool.Pool
	private, public string
}

func writeKeys(dir string) (string, string) {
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

func withDatabase(raw, database, user, pass string) string {
	u, err := url.Parse(raw)
	if err != nil {
		panic(err)
	}
	u.Path = "/" + database
	if user != "" {
		u.User = url.UserPassword(user, pass)
	}
	return u.String()
}

// The statements of the run without their filters by tenant_id (core.TenantGuard)
var unscoped testguard.Statements

// The answers checked against the OpenAPI document (internal/testcontract)
var contract *testcontract.Contract

func TestMain(m *testing.M) {
	os.Exit(run(m))
}

func run(m *testing.M) int {
	ctx := context.Background()
	dir, err := os.MkdirTemp("", "decisao-e2e-")
	if err != nil {
		panic(err)
	}
	defer os.RemoveAll(dir)
	adminURL := os.Getenv("TEST_DATABASE_ADMIN_URL")
	if adminURL == "" {
		embedded, stop, err := testpg.Start(dir, map[string]string{"fsync": "off", "synchronous_commit": "off",
			"full_page_writes": "off", "max_connections": "300"})
		if err != nil {
			panic(err)
		}
		defer stop()
		adminURL = embedded
	}
	// The role and the database of the run: the API is not a superuser, as in production
	database := fmt.Sprintf("decisao_e2e_%d", os.Getpid())
	root, err := pgx.Connect(ctx, adminURL)
	if err != nil {
		panic(err)
	}
	var exists bool
	root.QueryRow(ctx, "select exists (select 1 from pg_roles where rolname = 'decisao_app')").Scan(&exists)
	if !exists {
		if _, err := root.Exec(ctx, "create role decisao_app login password 'decisao'"); err != nil {
			panic(err)
		}
	}
	root.Exec(ctx, "drop database if exists "+database)
	if _, err := root.Exec(ctx, "create database "+database+" owner decisao_app"); err != nil {
		panic(err)
	}
	root.Close(ctx)
	// What a superuser does once in production (db/privileged.sql): the role of the row level
	// security and the LEAKPROOF of the searches
	privileged, err := pgx.Connect(ctx, withDatabase(adminURL, database, "", ""))
	if err != nil {
		panic(err)
	}
	if _, err := privileged.Exec(ctx, db.Privileged); err != nil {
		panic(err)
	}
	privileged.Close(ctx)
	shared.appURL = withDatabase(adminURL, database, "decisao_app", "decisao")
	shared.private, shared.public = writeKeys(dir)
	shared.admin, err = pgxpool.New(ctx, withDatabase(adminURL, database, "", ""))
	if err != nil {
		panic(err)
	}
	defer shared.admin.Close()
	core.TenantGuard = unscoped.Add
	settings, err := core.SettingsFrom(func(k string) string { return baseEnv("")[k] })
	if err != nil {
		panic(err)
	}
	db, err := core.Connect(ctx, settings)
	if err != nil {
		panic(err)
	}
	app, err := server.Build(settings, db)
	if err != nil {
		panic(err)
	}
	if err := server.Migrate(ctx, app); err != nil {
		panic(err)
	}
	// The plan of the signup without limits, the tests of the limits give a company a plan of
	// their own (platform_test, billing_test); and paid, for the tests of the invoices (the real
	// Essencial is free: its invoices are paid at once)
	if _, err := shared.admin.Exec(ctx, "update public.plan set max_users = null, max_stores = null, price = 79.90 where is_default"); err != nil {
		panic(err)
	}
	server.Fiber(app)
	if contract, err = testcontract.New(docs.Document); err != nil {
		panic(err)
	}
	db.Pool.Close()
	code := m.Run()
	return contract.Report(unscoped.Report(code))
}

func baseEnv(stubs string) map[string]string {
	return map[string]string{
		"DATABASE_URL":               shared.appURL,
		"DATABASE_MAX_CONNECTIONS":   "5",
		"JWT_PRIVATE_KEY_LOCATION":   shared.private,
		"JWT_PUBLIC_KEY_LOCATION":    shared.public,
		"STORAGE_BACKEND":            "memory",
		"MAIL_MOCK":                  "true",
		"JOBS_ENABLED":               "false",
		"BRASILAPI_URL":              stubs + "/brasilapi",
		"VIACEP_URL":                 stubs + "/viacep",
		"IBGE_URL":                   stubs + "/ibge",
		"EXTERNAL_LOOKUPS_ENABLED":   "true",
		"AUTH_RATE_LIMIT_PER_MINUTE": "0",
	}
}

// API is the API of one test, on its own server and pool
type API struct {
	t         *testing.T
	base      string
	app       *core.App
	http      *http.Client
	cnpjCalls *atomic.Int64
}

// start runs the API with these settings over the ones of the tests (key, value, ...)
func start(t *testing.T, overrides ...string) *API {
	t.Helper()
	calls := &atomic.Int64{}
	stubs := httptest.NewServer(stubHandler(calls))
	t.Cleanup(stubs.Close)
	env := baseEnv(stubs.URL)
	for i := 0; i+1 < len(overrides); i += 2 {
		env[overrides[i]] = overrides[i+1]
	}
	settings, err := core.SettingsFrom(func(k string) string { return env[k] })
	if err != nil {
		t.Fatalf("settings: %v", err)
	}
	db, err := core.Connect(context.Background(), settings)
	if err != nil {
		t.Fatalf("database: %v", err)
	}
	app, err := server.Build(settings, db)
	if err != nil {
		t.Fatalf("build: %v", err)
	}
	// The real server: fiber on fasthttp, on a port of the loopback
	listener, err := server.Listen(settings, "127.0.0.1:0")
	if err != nil {
		t.Fatalf("listen: %v", err)
	}
	api := server.Fiber(app)
	go server.Serve(api, listener)
	t.Cleanup(func() {
		api.Shutdown()
		db.Pool.Close()
	})
	return &API{t: t, base: "http://" + listener.Addr().String(), app: app, http: &http.Client{}, cnpjCalls: calls}
}

func writeJSON(w http.ResponseWriter, status int, body string) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	io.WriteString(w, body)
}

// BrasilAPI, ViaCEP and IBGE as the tests see them
func stubHandler(cnpjCalls *atomic.Int64) http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /brasilapi/cep/v2/{cep}", func(w http.ResponseWriter, r *http.Request) {
		switch r.PathValue("cep") {
		case "01310100":
			writeJSON(w, 200, `{"cep": "01310100", "state": "SP", "city": "São Paulo", "neighborhood": "Bela Vista",
				"street": "Avenida Paulista", "ibge": {"city": "3550308"}}`)
		case "99999999":
			w.WriteHeader(http.StatusBadGateway)
		default:
			writeJSON(w, 404, `{"message": "CEP não encontrado"}`)
		}
	})
	mux.HandleFunc("GET /viacep/ws/{cep}/json/", func(w http.ResponseWriter, r *http.Request) {
		if r.PathValue("cep") == "99999999" {
			writeJSON(w, 200, `{"cep": "99999-999", "logradouro": "Rua do Fallback", "bairro": "Centro", "localidade": "Curitiba", "uf": "PR", "ibge": "4106902"}`)
			return
		}
		writeJSON(w, 200, `{"erro": "true"}`)
	})
	mux.HandleFunc("GET /brasilapi/cnpj/v1/{cnpj}", func(w http.ResponseWriter, r *http.Request) {
		cnpjCalls.Add(1)
		cnpj := r.PathValue("cnpj")
		if cnpj != "19131243000197" {
			w.WriteHeader(http.StatusNotFound)
			return
		}
		writeJSON(w, 200, `{"cnpj": "`+cnpj+`", "razao_social": "EMPRESA TESTE LTDA", "nome_fantasia": "TESTE",
			"descricao_situacao_cadastral": "ATIVA", "data_inicio_atividade": "2013-10-03",
			"cnae_fiscal": 9430800, "cnae_fiscal_descricao": "Atividades de associações",
			"ddd_telefone_1": "1123456789", "cep": "01311902", "descricao_tipo_de_logradouro": "AVENIDA",
			"logradouro": "PAULISTA", "numero": "37", "complemento": "ANDAR 4", "bairro": "BELA VISTA",
			"municipio": "SAO PAULO", "codigo_municipio_ibge": 3550308, "uf": "SP"}`)
	})
	mux.HandleFunc("GET /brasilapi/banks/v1", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, `[
			{"ispb": "00360305", "name": "CAIXA ECONOMICA FEDERAL", "code": 104, "fullName": "Caixa Econômica Federal"},
			{"ispb": "00000000", "name": "BCO DO BRASIL S.A.", "code": 1, "fullName": "Banco do Brasil S.A."},
			{"ispb": "12345678", "name": "SEM CODIGO", "fullName": "Sem código COMPE"}]`)
	})
	mux.HandleFunc("GET /ibge/api/v1/localidades/estados/{state}/municipios", func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, `[{"id": 1200401, "nome": "Rio Branco"}, {"id": 1200013, "nome": "Acrelândia"}]`)
	})
	return mux
}

// Session is the answer of a signup or signin (AuthResponse)
type Session struct {
	Access, Refresh, UserID, CompanyID, Email string
	// TOTPStep is the step of the code an operator signed in with (operator)
	TOTPStep int64
}

func sessionOf(t *testing.T, auth any, email string) *Session {
	t.Helper()
	return &Session{Access: s(t, auth, "accessToken"), Refresh: s(t, auth, "refreshToken"),
		UserID: s(t, auth, "user.id"), CompanyID: s(t, auth, "company.id"), Email: email}
}

// Reply is an answer: status, headers and the body
type Reply struct {
	t      *testing.T
	Status int
	Header http.Header
	Body   []byte
}

func (r *Reply) Text() string { return string(r.Body) }

// JSON decodes the body (numbers as json.Number, so they keep their text); nil when empty
func (r *Reply) JSON() any {
	if len(r.Body) == 0 {
		return nil
	}
	return decode(r.Body)
}

func decode(data []byte) any {
	d := json.NewDecoder(bytes.NewReader(data))
	d.UseNumber()
	var v any
	if d.Decode(&v) != nil {
		return nil
	}
	return v
}

// ContentType is the media type, without parameters
func (r *Reply) ContentType() string {
	return strings.TrimSpace(strings.Split(r.Header.Get("Content-Type"), ";")[0])
}

// Expect asserts the status and answers the body
func (r *Reply) Expect(status int) any {
	r.t.Helper()
	if r.Status != status {
		r.t.Fatalf("expected %d, got %d (requestId %s): %s", status, r.Status, r.Header.Get("X-Request-Id"), r.Text())
	}
	return r.JSON()
}

// Problem asserts a problem+json with this status and code
func (r *Reply) Problem(status int, code string) any {
	r.t.Helper()
	body := r.Expect(status)
	if ct := r.ContentType(); ct != "application/problem+json" {
		r.t.Fatalf("content type %q: %s", ct, r.Text())
	}
	if got := str(at(body, "status")); got != strconv.Itoa(status) {
		r.t.Fatalf("status %s in the body: %s", got, r.Text())
	}
	if got := str(at(body, "code")); got != code {
		r.t.Fatalf("code %q, want %q: %s", got, code, r.Text())
	}
	if _, ok := at(body, "title").(string); !ok {
		r.t.Fatalf("no title: %s", r.Text())
	}
	if got := str(at(body, "requestId")); got != r.Header.Get("X-Request-Id") {
		r.t.Fatalf("requestId %q, header %q", got, r.Header.Get("X-Request-Id"))
	}
	return body
}

// Invalid asserts a validation error on the field
func (r *Reply) Invalid(field string) {
	r.t.Helper()
	body := r.Problem(422, "validation_error")
	errors, _ := at(body, "errors").(map[string]any)
	if _, ok := errors[field].([]any); !ok {
		r.t.Fatalf("no error on %s: %s", field, r.Text())
	}
}

// LocationID is the id at the end of the Location header
func (r *Reply) LocationID() string {
	r.t.Helper()
	location := r.Header.Get("Location")
	if location == "" {
		r.t.Fatalf("no Location: %d %s", r.Status, r.Text())
	}
	return location[strings.LastIndex(location, "/")+1:]
}

// at is the value at the path (a.b[0].c), nil when missing
func at(node any, path string) any {
	for _, part := range strings.Split(path, ".") {
		name, index := part, -1
		if open := strings.Index(part, "["); open >= 0 {
			name = part[:open]
			index, _ = strconv.Atoi(part[open+1 : len(part)-1])
		}
		if name != "" {
			m, ok := node.(map[string]any)
			if !ok {
				return nil
			}
			node = m[name]
		}
		if index >= 0 {
			a, ok := node.([]any)
			if !ok || index >= len(a) {
				return nil
			}
			node = a[index]
		}
	}
	return node
}

// str is a value as text: a string as it is, other values as JSON, nil as ""
func str(v any) string {
	switch v := v.(type) {
	case nil:
		return ""
	case string:
		return v
	case json.Number:
		return v.String()
	default:
		data, _ := json.Marshal(v)
		return string(data)
	}
}

// s is the value at the path as text; it fails when missing
func s(t *testing.T, node any, path string) string {
	t.Helper()
	v := at(node, path)
	if v == nil {
		data, _ := json.Marshal(node)
		t.Fatalf("no %s in %s", path, data)
	}
	return str(v)
}

// arr is the node as an array
func arr(t *testing.T, node any) []any {
	t.Helper()
	a, ok := node.([]any)
	if !ok {
		data, _ := json.Marshal(node)
		t.Fatalf("not an array: %s", data)
	}
	return a
}

// all is the text at the path of each element of the array
func all(t *testing.T, array any, path string) []string {
	t.Helper()
	var out []string
	for _, e := range arr(t, array) {
		out = append(out, str(at(e, path)))
	}
	return out
}

// find is the element of the array whose field has the value
func find(t *testing.T, array any, field, value string) any {
	t.Helper()
	for _, e := range arr(t, array) {
		if str(at(e, field)) == value {
			return e
		}
	}
	data, _ := json.Marshal(array)
	t.Fatalf("no %s=%s in %s", field, value, data)
	return nil
}

// jsonOf is the value as compact JSON, for comparisons
func jsonOf(v any) string {
	data, _ := json.Marshal(v)
	return string(data)
}

func eq[T comparable](t *testing.T, got, want T, context ...any) {
	t.Helper()
	if got != want {
		t.Fatalf("%v: got %v, want %v", fmt.Sprint(context...), got, want)
	}
}

func eqJSON(t *testing.T, got any, want string, context ...any) {
	t.Helper()
	w := decode([]byte(want))
	if jsonOf(got) != jsonOf(w) {
		t.Fatalf("%v: got %s, want %s", fmt.Sprint(context...), jsonOf(got), jsonOf(w))
	}
}

func eqList(t *testing.T, got []string, want ...string) {
	t.Helper()
	if strings.Join(got, "\x00") != strings.Join(want, "\x00") || len(got) != len(want) {
		t.Fatalf("got %q, want %q", got, want)
	}
}

func truth(t *testing.T, ok bool, context ...any) {
	t.Helper()
	if !ok {
		t.Fatal(context...)
	}
}

func unique() string { return strings.ReplaceAll(uuid.NewString(), "-", "")[:8] }

func email(name string) string { return name + "+" + unique() + "@e2e.test" }

func uuidV7() string { return uuid.Must(uuid.NewV7()).String() }

// cnpjOf adds the check digits: each character is worth its ASCII code - 48
func cnpjOf(base12 string) string {
	value := base12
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
		if rest := total % 11; rest < 2 {
			value += "0"
		} else {
			value += strconv.Itoa(11 - rest)
		}
	}
	return value
}

// cnpj is a valid alphanumeric CNPJ no other test uses
func cnpj() string { return cnpjOf("1" + strings.ToUpper(unique()[:6]) + "00001") }

// numericCNPJ is a valid CNPJ of digits only
func numericCNPJ() string {
	id := uuid.New()
	n := (uint64(id[0])<<24 | uint64(id[1])<<16 | uint64(id[2])<<8 | uint64(id[3])) % 100_000_000
	return cnpjOf(fmt.Sprintf("%08d0001", n))
}

type M = map[string]any
type A = []any

func signupBody(email, cnpj, tradeName string) M {
	return M{
		"user": M{"name": "Dona " + tradeName, "email": email, "password": password, "phone": "11999998888", "acceptTerms": true},
		"company": M{"cnpj": cnpj, "legalName": tradeName + " LTDA", "tradeName": tradeName,
			"taxRegime": "simples_nacional"},
	}
}

// Body of a request: nil, a value as JSON, raw JSON text, or a form
type rawJSON string

type form struct {
	contentType string
	data        []byte
}

// send makes a request; headers are name, value, ...
func (a *API) send(method, path string, body any, token string, headers ...string) *Reply {
	a.t.Helper()
	var reader io.Reader
	contentType := ""
	switch b := body.(type) {
	case nil:
	case rawJSON:
		reader, contentType = strings.NewReader(string(b)), "application/json"
	case form:
		reader, contentType = bytes.NewReader(b.data), b.contentType
	default:
		data, err := json.Marshal(b)
		if err != nil {
			a.t.Fatal(err)
		}
		reader, contentType = bytes.NewReader(data), "application/json"
	}
	request, err := http.NewRequest(method, a.base+path, reader)
	if err != nil {
		a.t.Fatal(err)
	}
	request.Header.Set("Accept", "application/json")
	if contentType != "" {
		request.Header.Set("Content-Type", contentType)
	}
	if token != "" {
		request.Header.Set("Authorization", "Bearer "+token)
	}
	for i := 0; i+1 < len(headers); i += 2 {
		if strings.EqualFold(headers[i], "Host") {
			// The client sends the Host of the request, not a header
			request.Host = headers[i+1]
			continue
		}
		request.Header.Set(headers[i], headers[i+1])
	}
	response, err := a.http.Do(request)
	if err != nil {
		a.t.Fatalf("%s %s: %v", method, path, err)
	}
	defer response.Body.Close()
	data, _ := io.ReadAll(response.Body)
	if response.Header.Get("Content-Encoding") == "" {
		contract.Check(method, path, response.StatusCode, response.Header.Get("Content-Type"), data)
	}
	return &Reply{t: a.t, Status: response.StatusCode, Header: response.Header, Body: data}
}

func token(session *Session) string {
	if session == nil {
		return ""
	}
	return session.Access
}

func (a *API) get(path string, session *Session) *Reply {
	a.t.Helper()
	return a.send("GET", path, nil, token(session))
}

func (a *API) post(path string, body any, session *Session) *Reply {
	a.t.Helper()
	if body == nil {
		body = M{}
	}
	return a.send("POST", path, body, token(session))
}

func (a *API) put(path string, body any, session *Session) *Reply {
	a.t.Helper()
	return a.send("PUT", path, body, token(session))
}

func (a *API) patch(path string, body any, session *Session) *Reply {
	a.t.Helper()
	return a.send("PATCH", path, body, token(session))
}

func (a *API) delete(path string, session *Session) *Reply {
	a.t.Helper()
	return a.send("DELETE", path, nil, token(session))
}

// create posts and answers the id of the Location header
func (a *API) create(session *Session, path string, body any) string {
	a.t.Helper()
	reply := a.post(path, body, session)
	reply.Expect(201)
	return reply.LocationID()
}

// signup makes a new company with its owner
func (a *API) signup(tradeName string) *Session {
	a.t.Helper()
	address := email("dona")
	auth := a.post("/v1/auth/signup", signupBody(address, cnpj(), tradeName), nil).Expect(201)
	return sessionOf(a.t, auth, address)
}

func (a *API) signin(address, pass string) *Session {
	a.t.Helper()
	auth := a.post("/v1/auth/signin", M{"email": address, "password": pass}, nil).Expect(200)
	return sessionOf(a.t, auth, address)
}

// roleID is the role of the company with this code (owner, admin, seller, ...)
func (a *API) roleID(session *Session, code string) string {
	a.t.Helper()
	roles := a.get("/v1/roles?size=100", session).Expect(200)
	return s(a.t, find(a.t, roles, "code", code), "id")
}

// invite invites the e-mail with the role and answers the token of the link in the e-mail
func (a *API) invite(owner *Session, address, role string) string {
	a.t.Helper()
	id := a.roleID(owner, role)
	a.post("/v1/users/invitations", M{"email": address, "roleIds": A{id}}, owner).Expect(201)
	return a.mailedToken(address, "invite")
}

// member is a new member of the owner's company with the role, signed in
func (a *API) member(owner *Session, role string) *Session {
	a.t.Helper()
	address := email(role)
	tok := a.invite(owner, address, role)
	auth := a.post("/v1/auth/invitations/"+tok+"/accept", M{"name": "Membro " + role, "password": password}, nil).Expect(200)
	return sessionOf(a.t, auth, address)
}

// mailedToken is the token in the link of the newest e-mail of this template sent to the address
func (a *API) mailedToken(address, template string) string {
	a.t.Helper()
	var link *string
	err := shared.admin.QueryRow(context.Background(), `select payload->>'link' from public.email_outbox
		where to_email = $1 and template = $2 order by created_at desc limit 1`,
		strings.ToLower(address), template).Scan(&link)
	if err != nil || link == nil {
		a.t.Fatalf("no %s e-mail to %s (%v)", template, address, err)
	}
	if i := strings.Index(*link, "token="); i >= 0 {
		return (*link)[i+6:]
	}
	return *link
}

// memberID is the member id of the user with this e-mail in the owner's company
func (a *API) memberID(owner *Session, address string) string {
	a.t.Helper()
	members := a.get("/v1/users?size=100", owner).Expect(200)
	return s(a.t, find(a.t, members, "user.email", address), "id")
}

func (a *API) unitID(session *Session, code string) string {
	a.t.Helper()
	return s(a.t, a.get("/v1/units?code="+code, session).Expect(200), "[0].id")
}

func (a *API) store(session *Session) string {
	a.t.Helper()
	return s(a.t, a.get("/v1/stores?sort=createdAt", session).Expect(200), "[0].id")
}

// ofCompany binds the company where the SQL says @tenant (its tenant_id), after the other
// arguments; a SQL of the company tables filters each of them by it
func ofCompany(t *testing.T, company, sql string, args []any) (string, []any) {
	t.Helper()
	if !strings.Contains(sql, "@tenant") {
		if company != "" {
			t.Fatalf("a company without @tenant: %s", sql)
		}
		return sql, args
	}
	if company == "" {
		t.Fatalf("@tenant without a company: %s", sql)
	}
	args = append(slices.Clone(args), company)
	return strings.ReplaceAll(sql, "@tenant", fmt.Sprintf("$%d", len(args))), args
}

// query runs SQL as the superuser (@tenant the company), and answers the rows as maps
func query(t *testing.T, company, sql string, args ...any) []map[string]any {
	t.Helper()
	ctx := context.Background()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	sql, args = ofCompany(t, company, sql, args)
	rows, err := tx.Query(ctx, sql, args...)
	if err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	out, err := pgx.CollectRows(rows, pgx.RowToMap)
	if err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	return out
}

// scalar is the single value of the SQL (@tenant the company)
func scalar[T any](t *testing.T, company, sql string, args ...any) T {
	t.Helper()
	ctx := context.Background()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	sql, args = ofCompany(t, company, sql, args)
	var v T
	if err := tx.QueryRow(ctx, sql, args...).Scan(&v); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	return v
}

// exec runs SQL as the superuser (@tenant the company)
func exec(t *testing.T, company, sql string, args ...any) {
	t.Helper()
	ctx := context.Background()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	sql, args = ofCompany(t, company, sql, args)
	if _, err := tx.Exec(ctx, sql, args...); err != nil {
		t.Fatalf("%s: %v", sql, err)
	}
	if err := tx.Commit(ctx); err != nil {
		t.Fatal(err)
	}
}

// pngImage is a small PNG, for the uploads
func pngImage() []byte {
	img := image.NewRGBA(image.Rect(0, 0, 40, 30))
	for y := range 30 {
		for x := range 40 {
			img.Set(x, y, color.RGBA{200, 30, 30, 255})
		}
	}
	var buf bytes.Buffer
	png.Encode(&buf, img)
	return buf.Bytes()
}

// fileForm is a multipart form with the file in the field "file", then the text fields
// (name, value, ...)
func fileForm(data []byte, name, contentType string, fields ...string) form {
	var buf bytes.Buffer
	w := multipart.NewWriter(&buf)
	for i := 0; i+1 < len(fields); i += 2 {
		w.WriteField(fields[i], fields[i+1])
	}
	header := make(map[string][]string)
	header["Content-Disposition"] = []string{fmt.Sprintf(`form-data; name="file"; filename="%s"`, name)}
	header["Content-Type"] = []string{contentType}
	part, _ := w.CreatePart(header)
	part.Write(data)
	w.Close()
	return form{contentType: w.FormDataContentType(), data: buf.Bytes()}
}

// action posts to an action route (complete, cancel, restore, ...) with a null body
func (a *API) action(path string, session *Session) *Reply {
	a.t.Helper()
	return a.send("POST", path, rawJSON("null"), token(session))
}

// size is the length of the array
func size(t *testing.T, node any) int {
	t.Helper()
	return len(arr(t, node))
}

// clone is a deep copy of a JSON value
func clone(v any) any { return decode([]byte(jsonOf(v))) }

// obj is the node as an object
func obj(t *testing.T, node any) map[string]any {
	t.Helper()
	m, ok := node.(map[string]any)
	if !ok {
		t.Fatalf("not an object: %s", jsonOf(node))
	}
	return m
}

// isText says whether the value at the path is a string
func isText(node any, path string) bool {
	_, ok := at(node, path).(string)
	return ok
}
