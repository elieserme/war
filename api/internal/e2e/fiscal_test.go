package e2e_test

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"io"
	"net/http"
	"net/http/httptest"
	"strconv"
	"strings"
	"sync"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// fakeACBr is the ACBr API as the tests see it (11 §2): the endpoint of tokens, the empresas,
// their configurations and certificates, and the cities of the NFS-e. The password of the
// certificate picks the answer: "senha" a valid one of the company, "outro" of another CNPJ,
// "vencido" expired, anything else refused.
type fakeACBr struct {
	server   *httptest.Server
	mu       sync.Mutex
	tokens   int
	empresas map[string]map[string]any
	nfe      map[string]map[string]any
	nfse     map[string]map[string]any
	nfce     map[string]map[string]any
	certs    map[string]bool
	// unauthorized: the next request with this token answers 401 (a token revoked)
	revoked string
	// the NFS-e (fiscal_documents_test.go)
	notas  map[string]*fakeNota
	nfes   map[string]*fakeNFe
	sent   []map[string]any
	emails int
	// the distribution of the DF-e (nfe_import_test.go): the XML of each key, and the keys
	// manifested (the XML is given only after the ciência)
	distXML    map[string]string
	manifested map[string]bool
}

const acbrClient, acbrSecret = "decisao-e2e", "segredo-e2e"

func newFakeACBr(t *testing.T) *fakeACBr {
	f := &fakeACBr{empresas: map[string]map[string]any{}, nfe: map[string]map[string]any{},
		nfse: map[string]map[string]any{}, nfce: map[string]map[string]any{}, certs: map[string]bool{}, notas: map[string]*fakeNota{},
		nfes: map[string]*fakeNFe{}, distXML: map[string]string{}, manifested: map[string]bool{}}
	mux := http.NewServeMux()
	mux.HandleFunc("POST /token", func(w http.ResponseWriter, r *http.Request) {
		r.ParseForm()
		if r.Form.Get("client_id") != acbrClient || r.Form.Get("client_secret") != acbrSecret ||
			r.Form.Get("grant_type") != "client_credentials" || !strings.Contains(r.Form.Get("scope"), "nfse") {
			writeJSON(w, 401, `{"error": "invalid_client"}`)
			return
		}
		f.mu.Lock()
		f.tokens++
		n := f.tokens
		f.mu.Unlock()
		writeJSON(w, 200, `{"access_token": "tok-`+string(rune('0'+n))+`", "expires_in": 2592000, "token_type": "Bearer"}`)
	})
	authorized := func(next http.HandlerFunc) http.HandlerFunc {
		return func(w http.ResponseWriter, r *http.Request) {
			token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
			f.mu.Lock()
			revoked := token == f.revoked
			f.mu.Unlock()
			if !strings.HasPrefix(token, "tok-") || revoked {
				writeJSON(w, 401, `{"error": {"code": "Unauthorized", "message": "Token inválido"}}`)
				return
			}
			next(w, r)
		}
	}
	read := func(r *http.Request) map[string]any {
		var body map[string]any
		data, _ := io.ReadAll(r.Body)
		json.Unmarshal(data, &body)
		return body
	}
	mux.HandleFunc("PUT /empresas/{cnpj}", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		cnpj := r.PathValue("cnpj")
		if f.empresas[cnpj] == nil {
			writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "Empresa não encontrada"}}`)
			return
		}
		f.empresas[cnpj] = read(r)
		writeJSON(w, 200, `{}`)
	}))
	mux.HandleFunc("POST /empresas", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		body := read(r)
		if body["email"] == "" || body["endereco"] == nil {
			writeJSON(w, 400, `{"error": {"code": "ValidationFailed", "message": "email obrigatório"}}`)
			return
		}
		f.empresas[body["cpf_cnpj"].(string)] = body
		writeJSON(w, 200, `{}`)
	}))
	mux.HandleFunc("PUT /empresas/{cnpj}/nfe", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		f.nfe[r.PathValue("cnpj")] = read(r)
		writeJSON(w, 200, `{}`)
	}))
	mux.HandleFunc("PUT /empresas/{cnpj}/nfce", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		f.nfce[r.PathValue("cnpj")] = read(r)
		writeJSON(w, 200, `{}`)
	}))
	mux.HandleFunc("PUT /empresas/{cnpj}/nfse", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		f.nfse[r.PathValue("cnpj")] = read(r)
		writeJSON(w, 200, `{}`)
	}))
	mux.HandleFunc("PUT /empresas/{cnpj}/certificado", authorized(func(w http.ResponseWriter, r *http.Request) {
		cnpj := r.PathValue("cnpj")
		f.mu.Lock()
		defer f.mu.Unlock()
		if f.empresas[cnpj] == nil {
			writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "Empresa não encontrada"}}`)
			return
		}
		body := read(r)
		if pfx, _ := base64.StdEncoding.DecodeString(body["certificado"].(string)); len(pfx) == 0 || pfx[0] != 0x30 {
			writeJSON(w, 400, `{"error": {"code": "InvalidCertificate", "message": "Arquivo inválido"}}`)
			return
		}
		holder, until := cnpj, time.Now().AddDate(1, 0, 0)
		switch body["password"] {
		case "senha":
		case "outro":
			holder = "11222333000181"
		case "vencido":
			until = time.Now().AddDate(0, 0, -2)
		default:
			writeJSON(w, 400, `{"error": {"code": "InvalidCertificatePassword", "message": "Senha do certificado inválida"}}`)
			return
		}
		f.certs[cnpj] = true
		writeJSON(w, 200, `{"id": "c1", "serial_number": "5A3F", "issuer_name": "AC SOLUTI Multipla v5",
			"not_valid_before": "`+time.Now().AddDate(0, 0, -10).UTC().Format(time.RFC3339)+`",
			"not_valid_after": "`+until.UTC().Format(time.RFC3339)+`", "thumbprint": "AB12CD34",
			"subject_name": "CN=LOJA A LTDA:`+holder+`", "cpf_cnpj": "`+holder+`", "nome_razao_social": "LOJA A LTDA"}`)
	}))
	mux.HandleFunc("DELETE /empresas/{cnpj}/certificado", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		if !f.certs[r.PathValue("cnpj")] {
			writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "Certificado não encontrado"}}`)
			return
		}
		delete(f.certs, r.PathValue("cnpj"))
		w.WriteHeader(204)
	}))
	mux.HandleFunc("GET /nfse/cidades/{ibge}", authorized(func(w http.ResponseWriter, r *http.Request) {
		switch r.PathValue("ibge") {
		case "3550308":
			writeJSON(w, 200, `{"codigo_ibge": "3550308", "uf": "SP", "municipio": "São Paulo", "provedor": "padrao",
				"ambientes": ["homologacao", "producao"], "credenciais": []}`)
		case "4106902":
			writeJSON(w, 200, `{"codigo_ibge": "4106902", "uf": "PR", "municipio": "Curitiba", "provedor": "ISSCuritiba",
				"ambientes": ["producao"], "credenciais": ["login", "senha"]}`)
		default:
			writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "Município não atendido"}}`)
		}
	}))
	f.nfseRoutes(mux, authorized, read)
	f.nfeRoutes(mux, authorized, read)
	f.eventRoutes(mux, authorized, read)
	f.distributionRoutes(mux, authorized, read)
	f.server = httptest.NewServer(mux)
	t.Cleanup(f.server.Close)
	return f
}

func (f *fakeACBr) hasCertificate(cnpj string) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.certs[cnpj]
}

func (f *fakeACBr) tokenCount() int {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.tokens
}

func (f *fakeACBr) get(m map[string]map[string]any, cnpj string) map[string]any {
	f.mu.Lock()
	defer f.mu.Unlock()
	return m[cnpj]
}

// fiscalAPI is the API with the fake ACBr API; the token of a test is its own (acbr_token
// is emptied, the table is global)
func fiscalAPI(t *testing.T) (*API, *fakeACBr) {
	f := newFakeACBr(t)
	if _, err := shared.admin.Exec(context.Background(), "delete from public.acbr_token"); err != nil {
		t.Fatal(err)
	}
	return start(t, "ACBR_CLIENT_ID", acbrClient, "ACBR_CLIENT_SECRET", acbrSecret,
		"ACBR_BASE_URL", f.server.URL, "ACBR_AUTH_URL", f.server.URL+"/token"), f
}

// fiscalCompany fills the registration the ACBr API requires
func (a *API) fiscalCompany(o *Session, city, ibge, state string) {
	a.t.Helper()
	a.put("/v1/companies/current", M{"legalName": "Loja A Ltda", "tradeName": "Loja A", "taxRegime": "simples_nacional",
		"stateRegistration": "110042490114", "municipalRegistration": "12345", "email": "fiscal@loja.com.br",
		"phone": "(11) 99999-0000", "zipCode": "01001000", "street": "Praça da Sé", "number": "1", "district": "Sé",
		"city": city, "cityIbgeCode": ibge, "state": state}, o).Expect(200)
}

// pfx is a stand-in for an A1: the fake reads only its first byte (a DER SEQUENCE)
var pfx = []byte{0x30, 0x82, 0x0a, 0x01, 0x02, 0x03}

func TestTheFiscalSettingsGoToTheACBrAPI(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	cnpj := o.CompanyID
	// The defaults, and what is missing: nothing was sent yet
	settings := api.get("/v1/fiscal/settings", o).Expect(200)
	eqJSON(t, at(settings, "available"), `true`)
	eq(t, s(t, settings, "nfe.environment"), "homologacao")
	eqJSON(t, at(settings, "nfe.nextNumberHomologacao"), `1`)
	eqJSON(t, at(settings, "nfe.crt"), `1`)
	eqJSON(t, at(settings, "certificate"), `null`)
	eqJSON(t, at(settings, "syncedAt"), `null`)
	eqJSON(t, at(settings, "missing"), `["email","address","certificate"]`)
	// Without the e-mail and the address the settings are kept and not sent
	kept := api.put("/v1/fiscal/settings", M{"nfse": M{"enabled": true, "nationalCode": "01.07.01", "issRate": "2.5"}}, o).Expect(200)
	eq(t, s(t, kept, "nfse.nationalCode"), "010701")
	eq(t, s(t, kept, "nfse.issRate"), "2.50")
	eqJSON(t, at(kept, "syncedAt"), `null`)
	truth(t, acbr.get(acbr.empresas, cnpj) == nil, "sent without the address")
	// The certificate needs the company at the ACBr API
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).
		Problem(422, "fiscal_company_incomplete")
	// With the registration: the empresa, the NF-e (CRT 1) and the NFS-e of São Paulo (Simples: opSimpNac 3)
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	synced := api.put("/v1/fiscal/settings", M{"nfe": M{"enabled": true, "series": 2, "cfopInternal": "5405"}}, o).Expect(200)
	truth(t, at(synced, "syncedAt") != nil, "not synced")
	eq(t, s(t, synced, "nfse.provider"), "padrao")
	eq(t, s(t, synced, "nfe.cfopInternal"), "5405")
	eqJSON(t, at(synced, "nfe.series"), `2`)
	eqJSON(t, at(synced, "missing"), `["certificate"]`)
	empresa := acbr.get(acbr.empresas, cnpj)
	eq(t, empresa["inscricao_municipal"].(string), "12345")
	eq(t, empresa["fone"].(string), "11999990000")
	eq(t, empresa["endereco"].(map[string]any)["codigo_municipio"].(string), "3550308")
	eqJSON(t, acbr.get(acbr.nfe, cnpj), `{"CRT":1,"ambiente":"homologacao"}`)
	eqJSON(t, acbr.get(acbr.nfse, cnpj)["regTrib"], `{"opSimpNac":3,"regApTribSN":1,"regEspTrib":0}`)
	// A change of the company is sent again with the next fiscal write
	eqJSON(t, at(api.get("/v1/companies/current", o).Expect(200), "municipalRegistration"), `"12345"`)
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	eqJSON(t, at(api.get("/v1/fiscal/settings", o).Expect(200), "syncedAt"), `null`)
	// Production is confirmed
	api.put("/v1/fiscal/settings", M{"nfe": M{"environment": "producao"}}, o).Invalid("confirmProduction")
	production := api.put("/v1/fiscal/settings", M{"nfe": M{"environment": "producao"}, "confirmProduction": true}, o).Expect(200)
	eq(t, s(t, production, "nfe.environment"), "producao")
	eq(t, acbr.get(acbr.nfe, cnpj)["ambiente"].(string), "producao")
	for field, body := range map[string]M{
		"nfe.environment":   {"nfe": M{"environment": "teste"}},
		"nfe.cfopInternal":  {"nfe": M{"cfopInternal": "6102"}},
		"nfe.series":        {"nfe": M{"series": 900}},
		"nfse.nationalCode": {"nfse": M{"nationalCode": "123"}},
		"nfse.issRate":      {"nfse": M{"issRate": 7}},
	} {
		api.put("/v1/fiscal/settings", body, o).Invalid(field)
	}
	// One token for all of it: the endpoint takes 4 an hour
	eq(t, acbr.tokenCount(), 1)
}

func TestTheCertificateIsSentToTheACBrAPIAndOnlyItsDataKept(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	cnpj := o.CompanyID
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	upload := func(password string, data []byte) *Reply {
		return api.send("PUT", "/v1/fiscal/certificate", fileForm(data, "a1.pfx", "application/x-pkcs12", "password", password), o.Access)
	}
	upload("", pfx).Invalid("password")
	upload("senha", []byte("texto")).Invalid("file")
	upload("errada", pfx).Problem(422, "certificate_invalid")
	// Of another CNPJ, or expired: refused and taken out of the ACBr API
	upload("outro", pfx).Invalid("file")
	truth(t, !acbr.hasCertificate(cnpj), "kept at the ACBr API")
	upload("vencido", pfx).Invalid("file")
	eqJSON(t, at(api.get("/v1/fiscal/settings", o).Expect(200), "certificate"), `null`)
	// The certificate of the company
	sent := upload("senha", pfx).Expect(200)
	eq(t, s(t, sent, "certificate.cnpj"), cnpj)
	eq(t, s(t, sent, "certificate.issuer"), "AC SOLUTI Multipla v5")
	eqJSON(t, at(sent, "certificate.expired"), `false`)
	left, _ := strconv.Atoi(s(t, sent, "certificate.daysLeft"))
	truth(t, left >= 364, "daysLeft ", left)
	eqJSON(t, at(sent, "missing"), `[]`)
	// The password is not kept anywhere
	eq(t, scalar[int64](t, "", "select count(*) from fiscal_settings where tenant_id = $1 and certificate_thumbprint = 'AB12CD34'", cnpj), int64(1))
	truth(t, !strings.Contains(api.get("/v1/fiscal/settings", o).Text(), "senha"), "the password in the answer")
	// A member without fiscal.manage reads (manager) or does not see (seller) it
	manager := api.member(o, "manager")
	eq(t, s(t, api.get("/v1/fiscal/settings", manager).Expect(200), "certificate.cnpj"), cnpj)
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), manager.Access).
		Problem(403, "forbidden")
	api.get("/v1/fiscal/settings", api.member(o, "seller")).Problem(403, "forbidden")
	// Removed
	api.delete("/v1/fiscal/certificate", manager).Problem(403, "forbidden")
	api.delete("/v1/fiscal/certificate", o).Expect(204)
	truth(t, !acbr.hasCertificate(cnpj), "kept at the ACBr API")
	eqJSON(t, at(api.get("/v1/fiscal/settings", o).Expect(200), "missing"), `["certificate"]`)
}

func TestThePrefectureCredentialsAreSealedAndSentWithTheNFSeConfiguration(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	cnpj := o.CompanyID
	api.fiscalCompany(o, "Curitiba", "4106902", "PR")
	// Curitiba asks a login of the prefecture
	city := api.get("/v1/fiscal/cities/4106902", o).Expect(200)
	eq(t, s(t, city, "provider"), "ISSCuritiba")
	eqJSON(t, at(city, "credentials"), `["login","senha"]`)
	api.get("/v1/fiscal/cities/9999999", o).Problem(404, "not_found")
	api.get("/v1/fiscal/cities/123", o).Invalid("ibge")
	settings := api.put("/v1/fiscal/settings", M{"nfse": M{"enabled": true, "nationalCode": "140101"}}, o).Expect(200)
	eqJSON(t, at(settings, "nfse.cityCredentials"), `["login","senha"]`)
	eqJSON(t, at(settings, "missing"), `["prefectureCredentials","certificate"]`)
	saved := api.put("/v1/fiscal/prefecture-credentials", M{"login": "loja", "password": "s3cr3t"}, o).Expect(200)
	eqJSON(t, at(saved, "nfse.prefectureCredentialsSet"), `true`)
	truth(t, !strings.Contains(api.get("/v1/fiscal/settings", o).Text(), "s3cr3t"), "the password in the answer")
	eqJSON(t, acbr.get(acbr.nfse, cnpj)["prefeitura"], `{"login":"loja","senha":"s3cr3t"}`)
	sealed := scalar[string](t, "", "select nfse_prefecture_sealed from fiscal_settings where tenant_id = $1", cnpj)
	truth(t, !strings.Contains(sealed, "s3cr3t") && !strings.Contains(sealed, "loja"), "not sealed")
	// Curitiba has no homologação (11 §10): known after the first sync, it is refused
	eqJSON(t, at(settings, "nfse.cityEnvironments"), `["producao"]`)
	api.put("/v1/fiscal/settings", M{"nfse": M{"municipalCode": "0101"}}, o).Invalid("nfse.environment")
	// A later change of the NFS-e sends them again (the configuration is replaced whole)
	api.put("/v1/fiscal/settings", M{"nfse": M{"environment": "producao"}, "confirmProduction": true}, o).Expect(200)
	eqJSON(t, acbr.get(acbr.nfse, cnpj)["prefeitura"], `{"login":"loja","senha":"s3cr3t"}`)
	eq(t, acbr.get(acbr.nfse, cnpj)["ambiente"].(string), "producao")
	// All blank removes them
	cleared := api.put("/v1/fiscal/prefecture-credentials", M{}, o).Expect(200)
	eqJSON(t, at(cleared, "nfse.prefectureCredentialsSet"), `false`)
	eqJSON(t, acbr.get(acbr.nfse, cnpj)["prefeitura"], `null`)
}

func TestARevokedACBrTokenIsAskedAgain(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	api.put("/v1/fiscal/settings", M{}, o).Expect(200)
	eq(t, acbr.tokenCount(), 1)
	acbr.mu.Lock()
	acbr.revoked = "tok-1"
	acbr.mu.Unlock()
	api.put("/v1/fiscal/settings", M{}, o).Expect(200)
	eq(t, acbr.tokenCount(), 2)
	// The token is shared: sealed in acbr_token, not in clear
	eq(t, scalar[int64](t, "", "select count(*) from acbr_token where access_token not like 'tok-%'"), int64(1))
}

func TestWithoutTheACBrAccountTheEmissionIsOff(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	eqJSON(t, at(api.get("/v1/fiscal/settings", o).Expect(200), "available"), `false`)
	api.put("/v1/fiscal/settings", M{}, o).Problem(503, "fiscal_unavailable")
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).
		Problem(503, "fiscal_unavailable")
	api.delete("/v1/fiscal/certificate", o).Problem(503, "fiscal_unavailable")
	api.put("/v1/fiscal/prefecture-credentials", M{"login": "x"}, o).Problem(503, "fiscal_unavailable")
	api.get("/v1/fiscal/cities/3550308", o).Problem(503, "fiscal_unavailable")
}

func TestTheOwnersAreWarnedBeforeTheCertificateExpires(t *testing.T) {
	api, _ := fiscalAPI(t)
	o := api.signup("Loja A")
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).Expect(200)
	until := scalar[time.Time](t, "", "select certificate_valid_until from fiscal_settings where tenant_id = $1", o.CompanyID)
	run := func(at time.Time) {
		t.Helper()
		if _, err := fiscal.Run(t.Context(), api.app, at); err != nil {
			t.Fatal(err)
		}
	}
	run(until.AddDate(0, 0, -40))
	eq(t, mails(t, o.Email, "certificate_expiring"), int64(0))
	run(until.AddDate(0, 0, -29))
	run(until.AddDate(0, 0, -28))
	eq(t, mails(t, o.Email, "certificate_expiring"), int64(1))
	// The job did not run at 7 days: the one at 1 day stands for it
	run(until.Add(-12 * time.Hour))
	eq(t, mails(t, o.Email, "certificate_expiring"), int64(2))
	run(until.Add(time.Hour))
	run(until.Add(48 * time.Hour))
	eq(t, mails(t, o.Email, "certificate_expired"), int64(1))
	eq(t, mails(t, o.Email, "certificate_expiring"), int64(2))
	// A new certificate starts the warnings again
	api.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).Expect(200)
	eqJSON(t, at(api.get("/v1/fiscal/settings", o).Expect(200), "missing"), `[]`)
}
