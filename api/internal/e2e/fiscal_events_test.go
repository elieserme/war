package e2e_test

// The events of the NF-e (11 §11.4): the carta de correção and the inutilização of numbers

import (
	"net/http"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/google/uuid"

	"decisao/internal/fiscal"
)

// eventRoutes are the CC-e and the inutilizações at the fake: pendente when sent, registrado
// when asked; a text with "recusar" is rejected by the "SEFAZ"
func (f *fakeACBr) eventRoutes(mux *http.ServeMux, authorized func(http.HandlerFunc) http.HandlerFunc,
	read func(*http.Request) map[string]any) {
	send := func(prefix, field string) http.HandlerFunc {
		return authorized(func(w http.ResponseWriter, r *http.Request) {
			body := read(r)
			f.mu.Lock()
			f.sent = append(f.sent, body)
			id := prefix + strconv.Itoa(len(f.sent))
			f.mu.Unlock()
			if text, _ := body[field].(string); strings.Contains(text, "recusar") {
				writeJSON(w, 200, `{"id": "`+id+`", "status": "rejeitado", "codigo_status": 573, "motivo_status": "Rejeição: Duplicidade de evento"}`)
				return
			}
			writeJSON(w, 200, `{"id": "`+id+`", "status": "pendente"}`)
		})
	}
	mux.HandleFunc("POST /nfe/{id}/carta-correcao", send("cce-", "correcao"))
	mux.HandleFunc("POST /nfe/inutilizacoes", send("inut-", "justificativa"))
	mux.HandleFunc("POST /nfce/inutilizacoes", send("inutc-", "justificativa"))
	asked := authorized(func(w http.ResponseWriter, r *http.Request) {
		writeJSON(w, 200, `{"id": "`+r.PathValue("id")+`", "status": "registrado", "codigo_status": 135,
			"motivo_status": "Evento registrado e vinculado a NF-e", "numero_protocolo": "135260000000001"}`)
	})
	mux.HandleFunc("GET /nfe/eventos/{id}", asked)
	mux.HandleFunc("GET /nfe/inutilizacoes/{id}", asked)
	mux.HandleFunc("GET /nfce/inutilizacoes/{id}", asked)
	file := authorized(func(w http.ResponseWriter, r *http.Request) {
		if r.PathValue("what") == "pdf" {
			w.Header().Set("Content-Type", "application/pdf")
			w.Write([]byte("%PDF-1.4 evento"))
			return
		}
		w.Header().Set("Content-Type", "application/xml")
		w.Write([]byte("<procEventoNFe/>"))
	})
	mux.HandleFunc("GET /nfe/eventos/{id}/{what}", file)
	mux.HandleFunc("GET /nfe/inutilizacoes/{id}/{what}", file)
	mux.HandleFunc("GET /nfce/inutilizacoes/{id}/{what}", file)
}

func TestTheCorrectionsAndTheInutilizationsOfTheNFe(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	customer := buyer(api, o, "SP")
	good := fiscalProduct(api, o, "BOM", "10", "85444200")
	wrong := fiscalProduct(api, o, "ERR", "10", "99999999")
	nfe := func(product string) any {
		body := saleBody(api, o, A{M{"productId": product, "quantity": "1"}})
		body["customerId"], body["complete"] = customer, true
		body["payments"] = A{M{"paymentMethodId": methodID(api, o, "pix"), "amount": "10.00"}}
		return api.post("/v1/sales-orders/"+api.create(o, "/v1/sales-orders", body)+"/nfe", M{}, o).Expect(202)
	}
	poll := func() {
		t.Helper()
		if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
			t.Fatal(err)
		}
	}
	first := s(t, nfe(good), "id")
	poll()
	pending := s(t, nfe(good), "id")
	correction := "/v1/fiscal-documents/" + first + "/correction"
	text := "Onde se lê Rua do Ouvidor, leia-se Rua do Ouvidor, 50, fundos."

	// The text, the status, the kind
	api.post(correction, M{"text": "Curto demais"}, o).Invalid("text")
	api.post(correction, M{"text": "Primeira linha da correção\nsegunda linha"}, o).Invalid("text")
	api.post("/v1/fiscal-documents/"+pending+"/correction", M{"text": text}, o).Problem(409, "invalid_status")
	nfse := uuid.NewString()
	exec(t, o.CompanyID, `insert into fiscal_document (tenant_id, id, kind, environment, source_type, source_id, source_code,
		status, amount, request, created_at) values (@tenant, $1, 'nfse', 'homologacao', 'service_order', $1, 'OS-1',
		'authorized', 10, '{}', now())`, nfse)
	api.post("/v1/fiscal-documents/"+nfse+"/correction", M{"text": text}, o).Problem(422, "fiscal_correction_nfse")
	seller := api.member(o, "seller")
	api.post(correction, M{"text": text}, seller).Problem(403, "forbidden")

	// Sent: pending, then registered by the job, with its PDF
	doc := api.post(correction, M{"text": text}, o).Expect(200)
	eq(t, s(t, doc, "corrections[0].status"), "pending")
	eqJSON(t, at(doc, "corrections[0].sequence"), "1")
	eqJSON(t, acbr.lastDPS(), `{"correcao": "`+text+`"}`)
	poll()
	doc = api.get("/v1/fiscal-documents/"+first, o).Expect(200)
	eq(t, s(t, doc, "corrections[0].status"), "registered")
	eq(t, s(t, doc, "corrections[0].protocol"), "135260000000001")
	event := s(t, doc, "corrections[0].id")
	eq(t, s(t, api.get("/v1/fiscal-events/"+event+"/pdf", o).Expect(200), "fileName"), "cce-1.pdf")
	// Refused by the SEFAZ: kept as rejected
	api.post(correction, M{"text": "Correção que a SEFAZ vai recusar agora"}, o).Problem(422, "fiscal_rejected")
	doc = api.get("/v1/fiscal-documents/"+first, o).Expect(200)
	eq(t, s(t, doc, "corrections[1].status"), "rejected")
	eq(t, s(t, doc, "corrections[1].messages[0].code"), "573")
	api.get("/v1/fiscal-events/"+s(t, doc, "corrections[1].id")+"/pdf", o).Problem(409, "invalid_status")
	// Up to 20
	exec(t, o.CompanyID, `insert into fiscal_event (tenant_id, id, kind, environment, document_id, sequence, text, status,
		created_at) select @tenant, gen_random_uuid(), 'correction', 'homologacao', $1, n, 'Outra correção da nota', 'registered',
		now() - interval '40 days' from generate_series(2, 20) n`, first)
	api.post(correction, M{"text": text}, o).Problem(422, "fiscal_correction_limit")

	// The inutilização: numbers the numbering passed, without a live NF-e
	rejected := nfe(wrong)
	eq(t, s(t, rejected, "status"), "rejected")
	eq(t, s(t, rejected, "number"), "3")
	inutilize := func(start, end int, reason string) *Reply {
		return api.post("/v1/fiscal/inutilizations", M{"start": start, "end": end, "reason": reason}, o)
	}
	reason := "Número pulado por falha na emissão"
	inutilize(2, 3, reason).Invalid("start")
	inutilize(3, 4, reason).Invalid("end")
	inutilize(3, 1003, reason).Invalid("end")
	inutilize(3, 3, "Curto").Invalid("reason")
	api.post("/v1/fiscal/inutilizations", M{"start": 3, "end": 3, "reason": reason}, seller).Problem(403, "forbidden")
	done := inutilize(3, 3, reason).Expect(201)
	eq(t, s(t, done, "status"), "pending")
	eqJSON(t, acbr.lastDPS(), `{"ambiente": "homologacao", "cnpj": "`+o.CompanyID+`", "ano": `+
		strconv.Itoa(time.Now().Year()%100)+`, "serie": 1, "numero_inicial": 3, "numero_final": 3, "justificativa": "`+reason+`"}`)
	inutilize(3, 3, reason).Invalid("start")
	poll()
	list := api.get("/v1/fiscal/inutilizations", o).Expect(200)
	eq(t, s(t, list, "[0].status"), "registered")
	eqJSON(t, at(list, "[0].start"), "3")
	eq(t, s(t, api.get("/v1/fiscal-events/"+s(t, list, "[0].id")+"/xml", o).Expect(200), "fileName"), "inutilizacao-3-3.xml")
	// The number inutilized is not given again
	eq(t, s(t, nfe(good), "number"), "4")
	// Refused by the SEFAZ: the numbers stay free
	eq(t, s(t, nfe(wrong), "number"), "5")
	inutilize(5, 5, "Inutilização que a SEFAZ vai recusar").Problem(422, "fiscal_rejected")
	inutilize(5, 5, reason).Expect(201)
	eq(t, len(api.get("/v1/fiscal/inutilizations", o).Expect(200).([]any)), 3)

	// The events count in the notas of the month: 5 NF-e, 1 NFS-e, 2 corrections and 3
	// inutilizações (the 19 corrections of 40 days ago do not)
	eqJSON(t, at(api.get("/v1/billing/subscription", o).Expect(200), "usage.fiscalDocuments"), "11")
	// Of another company: not found
	b := api.signup("Loja B")
	api.post(correction, M{"text": text}, b).Problem(404, "not_found")
	api.get("/v1/fiscal-events/"+event+"/pdf", b).Problem(404, "not_found")
}
