package e2e_test

// The NFS-e of a service order (11 §4, §6): issued, followed by the job, downloaded and cancelled

import (
	"encoding/json"
	"net/http"
	"strconv"
	"strings"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// fakeNota is an NFS-e at the fake: processando until the job asks (then autorizada), unless
// stuck. A cTribNac 990101 (no ISSQN) is refused; a motivo with "recusar" has its cancellation refused.
type fakeNota struct {
	id, referencia string
	status         string
	stuck          bool
	cancel         string
}

func (f *fakeACBr) nfseRoutes(mux *http.ServeMux, authorized func(http.HandlerFunc) http.HandlerFunc,
	read func(*http.Request) map[string]any) {
	nota := func(n *fakeNota) string {
		body := map[string]any{"id": n.id, "status": n.status, "referencia": n.referencia, "ambiente": "homologacao",
			"mensagens": []any{}}
		if n.status == "autorizada" || n.status == "cancelada" {
			body["numero"], body["codigo_verificacao"] = "101", "ABC123"
			body["link_url"] = "https://nfse.example/101"
			body["data_emissao"] = "2026-11-22T10:00:00-03:00"
			body["DPS"] = map[string]any{"serie": "1", "nDPS": "7"}
		}
		data, _ := json.Marshal(body)
		return string(data)
	}
	mux.HandleFunc("POST /nfse/dps", authorized(func(w http.ResponseWriter, r *http.Request) {
		body := read(r)
		f.mu.Lock()
		defer f.mu.Unlock()
		f.sent = append(f.sent, body)
		ref, _ := body["referencia"].(string)
		for _, n := range f.notas {
			if n.referencia == ref {
				writeJSON(w, 200, nota(n))
				return
			}
		}
		code, _ := at(body, "infDPS.serv.cServ.cTribNac").(string)
		if code == "990101" {
			writeJSON(w, 400, `{"error": {"code": "ValidationFailed", "message": "Código de tributação nacional inexistente"}}`)
			return
		}
		n := &fakeNota{id: "nfse-" + strconv.Itoa(len(f.notas)+1), referencia: ref, status: "processando"}
		f.notas[n.id] = n
		writeJSON(w, 200, nota(n))
	}))
	mux.HandleFunc("GET /nfse/{id}", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		n := f.notas[r.PathValue("id")]
		if n == nil {
			writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "NFS-e não encontrada"}}`)
			return
		}
		if n.status == "processando" && !n.stuck {
			n.status = "autorizada"
		}
		writeJSON(w, 200, nota(n))
	}))
	mux.HandleFunc("POST /nfse/{id}/cancelamento", authorized(func(w http.ResponseWriter, r *http.Request) {
		body := read(r)
		f.mu.Lock()
		defer f.mu.Unlock()
		n := f.notas[r.PathValue("id")]
		if strings.Contains(body["motivo"].(string), "recusar") {
			writeJSON(w, 200, `{"id": "c1", "status": "rejeitado", "mensagens": [{"codigo": "E1", "descricao": "Prazo de cancelamento expirado"}]}`)
			return
		}
		n.cancel = "pendente"
		writeJSON(w, 200, `{"id": "c1", "status": "pendente", "mensagens": []}`)
	}))
	// One pattern for the three: ServeMux takes no /nfse/{id}/pdf beside /nfse/cidades/{ibge}
	mux.HandleFunc("GET /nfse/{id}/{what}", authorized(func(w http.ResponseWriter, r *http.Request) {
		switch r.PathValue("what") {
		case "cancelamento":
			f.mu.Lock()
			defer f.mu.Unlock()
			n := f.notas[r.PathValue("id")]
			n.cancel, n.status = "concluido", "cancelada"
			writeJSON(w, 200, `{"id": "c1", "status": "concluido", "mensagens": []}`)
		case "pdf":
			w.Header().Set("Content-Type", "application/pdf")
			w.Write([]byte("%PDF-1.4 danfse"))
		case "xml":
			w.Header().Set("Content-Type", "application/xml")
			w.Write([]byte("<NFSe/>"))
		default:
			http.NotFound(w, r)
		}
	}))
	mux.HandleFunc("POST /nfse/{id}/email", authorized(func(w http.ResponseWriter, r *http.Request) {
		f.mu.Lock()
		defer f.mu.Unlock()
		f.emails++
		writeJSON(w, 200, `{"id": "e1", "status": "pending"}`)
	}))
}

func (f *fakeACBr) lastDPS() map[string]any {
	f.mu.Lock()
	defer f.mu.Unlock()
	return f.sent[len(f.sent)-1]
}

func (f *fakeACBr) stick(stuck bool) {
	f.mu.Lock()
	defer f.mu.Unlock()
	for _, n := range f.notas {
		n.stuck = stuck
	}
}

// nfseCompany is a company ready for the NFS-e: the registration, the certificate and the
// settings of the service
func (a *API) nfseCompany(o *Session) {
	a.t.Helper()
	a.fiscalCompany(o, "São Paulo", "3550308", "SP")
	a.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).Expect(200)
	a.put("/v1/fiscal/settings", M{"nfse": M{"enabled": true, "nationalCode": "14.01.01", "issRate": "2"}}, o).Expect(200)
}

// completedOrder is an order of a customer with CPF and address: a part (50) and 1.5 h of
// labor (120), 17 of discount, completed
func completedOrder(api *API, o *Session) (string, string) {
	api.t.Helper()
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Carlos Souza", "document": "52998224725",
		"email": "carlos@cliente.com.br", "phone": "11988887777", "addresses": A{M{"street": "Rua Augusta", "number": "500",
			"district": "Consolação", "city": "São Paulo", "cityIbgeCode": "3550308", "state": "SP", "zipCode": "01304000"}}})
	body := serviceOrder(api, o, customer, A{M{"productId": part(api, o), "quantity": "1"}, M{"productId": labor(api, o), "quantity": "1.5"}})
	body["discountAmount"] = "17"
	id := api.create(o, "/v1/service-orders", body)
	moveTo(api, o, id, "in_progress", 200)
	order := act(api, o, id, "complete", M{"solution": "Troca da tela"}).Expect(200)
	return id, s(api.t, order, "code")
}

func TestAnNFSeIsIssuedFromACompletedServiceOrder(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	id, code := completedOrder(api, o)
	issue := "/v1/service-orders/" + id + "/nfse"
	// Not ready: the NFS-e is off
	api.post(issue, M{}, o).Problem(422, "fiscal_not_ready")
	api.nfseCompany(o)
	doc := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, doc, "status"), "pending")
	eq(t, s(t, doc, "kind"), "nfse")
	eq(t, s(t, doc, "sourceCode"), code)
	eq(t, s(t, doc, "customerName"), "Carlos Souza")
	// 120 of services less their share of the discount: 17 × 120/170 = 12
	eq(t, s(t, doc, "amount"), "108.00")
	docID := s(t, doc, "id")
	// The DPS: the referencia, the services, the tomador with CPF and address
	dps := acbr.lastDPS()
	eq(t, dps["referencia"].(string), docID)
	eq(t, dps["ambiente"].(string), "homologacao")
	eq(t, dps["provedor"].(string), "padrao")
	eqJSON(t, at(dps, "infDPS.valores.vServPrest.vServ"), `120`)
	eqJSON(t, at(dps, "infDPS.valores.vDescCondIncond.vDescIncond"), `12`)
	eqJSON(t, at(dps, "infDPS.valores.trib.tribMun"), `{"pAliq": 2, "tpRetISSQN": 1, "tribISSQN": 1}`)
	eq(t, s(t, dps, "infDPS.serv.cServ.cTribNac"), "140101")
	description := s(t, dps, "infDPS.serv.cServ.xDescServ")
	truth(t, strings.Contains(description, "1.5 x Mão de obra") && strings.Contains(description, "Celular X10, série SN-123") &&
		!strings.Contains(description, "Tela"), description)
	eq(t, s(t, dps, "infDPS.prest.CNPJ"), o.CompanyID)
	eq(t, s(t, dps, "infDPS.toma.CPF"), "52998224725")
	eq(t, s(t, dps, "infDPS.toma.end.endNac.cMun"), "3550308")
	eq(t, s(t, dps, "infDPS.toma.end.nro"), "500")
	// One live NFS-e per order
	api.post(issue, M{}, o).Problem(409, "fiscal_document_exists")
	// The job follows it: authorized, its XML in the storage
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	authorized := api.get("/v1/fiscal-documents/"+docID, o).Expect(200)
	eq(t, s(t, authorized, "status"), "authorized")
	eq(t, s(t, authorized, "number"), "101")
	eq(t, s(t, authorized, "verificationCode"), "ABC123")
	truth(t, at(authorized, "authorizedAt") != nil, "authorizedAt")
	truth(t, scalar[*string](t, "", "select xml_path from fiscal_document where id = $1", docID) != nil, "the XML not kept")
	// The list of the order, the files, the e-mail
	list := api.get("/v1/fiscal-documents?sourceId="+id, o).Expect(200)
	eq(t, len(list.([]any)), 1)
	eq(t, s(t, api.get("/v1/fiscal-documents/"+docID+"/pdf", o).Expect(200), "fileName"), "nfse-101.pdf")
	truth(t, scalar[*string](t, "", "select pdf_path from fiscal_document where id = $1", docID) != nil, "the PDF not kept")
	api.post("/v1/fiscal-documents/"+docID+"/email", M{"emails": A{"x"}}, o).Invalid("emails[0]")
	api.post("/v1/fiscal-documents/"+docID+"/email", M{}, o).Expect(204)
	eq(t, acbr.emails, 1)
	// The cancellation: the reason, a refusal of the prefecture, then cancelled by the job
	cancel := "/v1/fiscal-documents/" + docID + "/cancel"
	api.post(cancel, M{"reason": "erro"}, o).Invalid("reason")
	api.post(cancel, M{"reason": "Pode recusar este pedido"}, o).Problem(422, "fiscal_rejected")
	eq(t, s(t, api.get("/v1/fiscal-documents/"+docID, o).Expect(200), "status"), "authorized")
	eq(t, s(t, api.post(cancel, M{"reason": "Serviço lançado em duplicidade"}, o).Expect(200), "status"), "cancelling")
	refreshed := api.post("/v1/fiscal-documents/"+docID+"/refresh", M{}, o).Expect(200)
	eq(t, s(t, refreshed, "status"), "cancelled")
	eq(t, s(t, refreshed, "cancelReason"), "Serviço lançado em duplicidade")
	// Cancelled, the order has its NFS-e issued again
	eq(t, s(t, api.post(issue, M{}, o).Expect(202), "status"), "pending")
}

func TestARefusedNFSeIsAnErrorAndIssuedAgain(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	api.nfseCompany(o)
	id, _ := completedOrder(api, o)
	open := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	api.post("/v1/service-orders/"+open+"/nfse", M{}, o).Problem(409, "invalid_status")
	// Refused by the ACBr API: an error with its message, and nothing live
	api.put("/v1/fiscal/settings", M{"nfse": M{"nationalCode": "99.01.01"}}, o).Expect(200)
	refused := api.post("/v1/service-orders/"+id+"/nfse", M{}, o).Expect(202)
	eq(t, s(t, refused, "status"), "error")
	eq(t, s(t, refused, "messages[0].description"), "Código de tributação nacional inexistente")
	api.put("/v1/fiscal/settings", M{"nfse": M{"nationalCode": "140101"}}, o).Expect(200)
	again := api.post("/v1/service-orders/"+id+"/nfse", M{}, o).Expect(202)
	eq(t, s(t, again, "status"), "pending")
	// Without an answer in 24 h, an error
	acbr.stick(true)
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Hour)); err != nil {
		t.Fatal(err)
	}
	eq(t, s(t, api.get("/v1/fiscal-documents/"+s(t, again, "id"), o).Expect(200), "status"), "pending")
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(25*time.Hour)); err != nil {
		t.Fatal(err)
	}
	late := api.get("/v1/fiscal-documents/"+s(t, again, "id"), o).Expect(200)
	eq(t, s(t, late, "status"), "error")
	eq(t, s(t, late, "messages[0].code"), "timeout")
	// The list by status, and who may issue
	eq(t, len(api.get("/v1/fiscal-documents?status=error", o).Expect(200).([]any)), 2)
	api.get("/v1/fiscal-documents?status=nope", o).Invalid("status")
}
