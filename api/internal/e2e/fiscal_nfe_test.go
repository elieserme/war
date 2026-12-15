package e2e_test

// The NF-e of a sale (11 §5): the body for the SEFAZ, the number reserved and given again after
// a rejection, the payments, the cancellation within 24 h

import (
	"encoding/json"
	"net/http"
	"strconv"
	"strings"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// fakeNFe is an NF-e at the fake: pendente until the job asks (then autorizado). An item with
// NCM 99999999 is rejected by the "SEFAZ"; a justificativa with "recusar" has its cancellation
// refused.
type fakeNFe struct {
	id, referencia string
	status         string
	series, number int
	model          int
	// key is the one the nota asked (infNFe.Id, the contingência off-line), else the fixed one
	key string
}

func (f *fakeACBr) nfeRoutes(mux *http.ServeMux, authorized func(http.HandlerFunc) http.HandlerFunc,
	read func(*http.Request) map[string]any) {
	answer := func(n *fakeNFe) string {
		body := map[string]any{"id": n.id, "status": n.status, "referencia": n.referencia, "ambiente": "homologacao",
			"modelo": n.model, "serie": n.series, "numero": n.number}
		switch n.status {
		case "autorizado", "cancelado":
			body["chave"] = "35261112345678000195550010000000011000000017"
			if n.model == 65 {
				body["chave"] = "35261112345678000195650010000000011000000017"
			}
			if n.key != "" {
				body["chave"] = n.key
			}
			body["data_emissao"] = "2026-11-22T10:00:00-03:00"
			body["autorizacao"] = map[string]any{"status": "registrado", "codigo_status": 100, "motivo_status": "Autorizado o uso da NF-e"}
		case "rejeitado":
			body["autorizacao"] = map[string]any{"status": "rejeitado", "codigo_status": 778,
				"motivo_status": "Rejeição: Informado NCM inexistente"}
		}
		data, _ := json.Marshal(body)
		return string(data)
	}
	for _, kind := range []string{"nfe", "nfce"} {
		model := 55
		if kind == "nfce" {
			model = 65
		}
		mux.HandleFunc("POST /"+kind, authorized(func(w http.ResponseWriter, r *http.Request) {
			body := read(r)
			f.mu.Lock()
			defer f.mu.Unlock()
			f.sent = append(f.sent, body)
			ref, _ := body["referencia"].(string)
			for _, n := range f.nfes {
				if n.referencia == ref {
					writeJSON(w, 200, answer(n))
					return
				}
			}
			series, _ := at(body, "infNFe.ide.serie").(float64)
			number, _ := at(body, "infNFe.ide.nNF").(float64)
			n := &fakeNFe{id: kind + "-" + strconv.Itoa(len(f.nfes)+1), model: model, referencia: ref, status: "pendente", series: int(series),
				number: int(number)}
			if id, _ := at(body, "infNFe.Id").(string); strings.HasPrefix(id, "NFe") {
				n.key = id[3:]
			}
			for _, item := range at(body, "infNFe.det").([]any) {
				if at(item, "prod.NCM") == "99999999" {
					n.status = "rejeitado"
				}
			}
			f.nfes[n.id] = n
			writeJSON(w, 200, answer(n))
		}))
		mux.HandleFunc("GET /"+kind+"/{id}", authorized(func(w http.ResponseWriter, r *http.Request) {
			f.mu.Lock()
			defer f.mu.Unlock()
			n := f.nfes[r.PathValue("id")]
			if n == nil {
				writeJSON(w, 404, `{"error": {"code": "NotFound", "message": "NF-e não encontrada"}}`)
				return
			}
			if n.status == "pendente" {
				n.status = "autorizado"
			}
			writeJSON(w, 200, answer(n))
		}))
		mux.HandleFunc("POST /"+kind+"/{id}/cancelamento", authorized(func(w http.ResponseWriter, r *http.Request) {
			body := read(r)
			if strings.Contains(body["justificativa"].(string), "recusar") {
				writeJSON(w, 200, `{"id": "e1", "status": "rejeitado", "codigo_status": 501, "motivo_status": "Rejeição: prazo de cancelamento superior ao previsto"}`)
				return
			}
			writeJSON(w, 200, `{"id": "e1", "status": "pendente"}`)
		}))
		mux.HandleFunc("POST /"+kind+"/{id}/email", authorized(func(w http.ResponseWriter, r *http.Request) {
			f.mu.Lock()
			f.emails++
			f.mu.Unlock()
			w.WriteHeader(204)
		}))
		mux.HandleFunc("GET /"+kind+"/{id}/{what}", authorized(func(w http.ResponseWriter, r *http.Request) {
			switch r.PathValue("what") {
			case "cancelamento":
				f.mu.Lock()
				defer f.mu.Unlock()
				f.nfes[r.PathValue("id")].status = "cancelado"
				writeJSON(w, 200, `{"id": "e1", "status": "registrado", "codigo_status": 135, "motivo_status": "Evento registrado e vinculado a NF-e"}`)
			case "pdf":
				w.Header().Set("Content-Type", "application/pdf")
				w.Write([]byte("%PDF-1.4 danfe"))
			case "xml":
				w.Header().Set("Content-Type", "application/xml")
				if kind == "nfce" {
					w.Write([]byte(`<nfeProc versao="4.00"><NFe><infNFe/><infNFeSupl><qrCode><![CDATA[https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=35261112345678000195650010000000011000000017|3|2]]></qrCode><urlChave>https://www.homologacao.nfce.fazenda.sp.gov.br/consulta</urlChave></infNFeSupl></NFe></nfeProc>`))
					return
				}
				w.Write([]byte("<nfeProc/>"))
			default:
				http.NotFound(w, r)
			}
		}))
	}
}

// nfeCompany is a company ready for the NF-e: the registration, the certificate, the NF-e on
func (a *API) nfeCompany(o *Session) {
	a.t.Helper()
	a.fiscalCompany(o, "São Paulo", "3550308", "SP")
	a.send("PUT", "/v1/fiscal/certificate", fileForm(pfx, "a1.pfx", "application/x-pkcs12", "password", "senha"), o.Access).Expect(200)
	a.put("/v1/fiscal/settings", M{"nfe": M{"enabled": true, "additionalInfo": "Troca em 7 dias"}}, o).Expect(200)
}

// barcodes of the products of the tests (one is unique per company)
var barcodes = map[string]any{"CABO": "7891000315507"}

// fiscalProduct is a product with 10 in stock and its NCM
func fiscalProduct(api *API, o *Session, sku, price, ncm string) string {
	api.t.Helper()
	id := api.create(o, "/v1/products", M{"sku": sku, "name": "Produto " + sku, "unitId": api.unitID(o, "UN"),
		"salePrice": price, "ncm": ncm, "cstCsosn": "102", "barcode": barcodes[sku]})
	warehouse := s(api.t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "[0].id")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial",
		"items": A{M{"productId": id, "quantity": "10", "unitCost": "4"}}}, o).Expect(201)
	return id
}

// buyer is a customer with CPF and address, in Rio de Janeiro (another state)
func buyer(api *API, o *Session, state string) string {
	city, ibge := "São Paulo", "3550308"
	if state == "RJ" {
		city, ibge = "Rio de Janeiro", "3304557"
	}
	return api.create(o, "/v1/partners", M{"personType": "individual", "name": "Ana Lima", "document": "52998224725",
		"email": "ana@cliente.com.br", "addresses": A{M{"street": "Rua do Ouvidor", "number": "50", "district": "Centro",
			"city": city, "cityIbgeCode": ibge, "state": state, "zipCode": "20040030"}}})
}

// completedSale is a sale of a product (2 × 19.90) and a service (30), 10 of freight, paid
// with pix (60) and cash (19.80, 30 given)
func completedSale(api *API, o *Session, customer, product string) string {
	api.t.Helper()
	service := api.create(o, "/v1/products", M{"sku": "INST", "name": "Instalação", "kind": "service",
		"unitId": api.unitID(o, "HR"), "salePrice": "30"})
	body := saleBody(api, o, A{M{"productId": product, "quantity": "2"}, M{"productId": service, "quantity": "1"}})
	body["customerId"], body["freightAmount"], body["complete"] = customer, "10", true
	body["payments"] = A{
		M{"paymentMethodId": methodID(api, o, "pix"), "amount": "60.00"},
		M{"paymentMethodId": methodID(api, o, "cash"), "amount": "19.80", "receivedAmount": "30"},
	}
	return api.create(o, "/v1/sales-orders", body)
}

func TestAnNFeIsIssuedFromACompletedSale(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	product := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	sale := completedSale(api, o, buyer(api, o, "RJ"), product)
	issue := "/v1/sales-orders/" + sale + "/nfe"
	api.post(issue, M{}, o).Problem(422, "fiscal_not_ready")
	api.nfeCompany(o)
	doc := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, doc, "kind"), "nfe")
	eq(t, s(t, doc, "status"), "pending")
	eq(t, s(t, doc, "series"), "1")
	eq(t, s(t, doc, "number"), "1")
	// The products and the freight: 39.80 + 10
	eq(t, s(t, doc, "amount"), "49.80")
	docID := s(t, doc, "id")
	body := acbr.lastDPS()
	eq(t, body["referencia"].(string), docID)
	eqJSON(t, at(body, "infNFe.ide.cUF"), `35`)
	eqJSON(t, at(body, "infNFe.ide.nNF"), `1`)
	eqJSON(t, at(body, "infNFe.ide.idDest"), `2`)
	eqJSON(t, at(body, "infNFe.ide.indFinal"), `1`)
	eqJSON(t, at(body, "infNFe.emit.CRT"), `1`)
	eq(t, s(t, body, "infNFe.dest.CPF"), "52998224725")
	eq(t, s(t, body, "infNFe.dest.xNome"), "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL")
	eqJSON(t, at(body, "infNFe.dest.indIEDest"), `9`)
	eq(t, s(t, body, "infNFe.dest.enderDest.UF"), "RJ")
	// The service is left out; the CFOP follows the other state
	eq(t, len(at(body, "infNFe.det").([]any)), 1)
	eq(t, s(t, body, "infNFe.det[0].prod.CFOP"), "6102")
	eq(t, s(t, body, "infNFe.det[0].prod.NCM"), "85444200")
	eq(t, s(t, body, "infNFe.det[0].prod.cEAN"), "7891000315507")
	eqJSON(t, at(body, "infNFe.det[0].prod.vFrete"), `10`)
	eqJSON(t, at(body, "infNFe.det[0].imposto.ICMS"), `{"ICMSSN102": {"CSOSN": "102", "orig": 0}}`)
	eqJSON(t, at(body, "infNFe.total.ICMSTot.vNF"), `49.8`)
	eqJSON(t, at(body, "infNFe.transp.modFrete"), `0`)
	// The payments of a sale with a service go in proportion: 60 and 19.80 of 79.80 on 49.80
	eqJSON(t, at(body, "infNFe.pag.detPag"), `[{"indPag": 0, "tPag": "17", "vPag": 37.44, "card": {"tpIntegra": 2}},
		{"indPag": 0, "tPag": "01", "vPag": 12.36}]`)
	truth(t, strings.Contains(s(t, body, "infNFe.infAdic.infCpl"), "SIMPLES NACIONAL") &&
		strings.Contains(s(t, body, "infNFe.infAdic.infCpl"), "Troca em 7 dias"), "infCpl")
	api.post(issue, M{}, o).Problem(409, "fiscal_document_exists")
	// The job: authorized with its key, the XML kept
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	authorized := api.get("/v1/fiscal-documents/"+docID, o).Expect(200)
	eq(t, s(t, authorized, "status"), "authorized")
	eq(t, s(t, authorized, "accessKey"), "35261112345678000195550010000000011000000017")
	eq(t, s(t, authorized, "messages[0].description"), "Autorizado o uso da NF-e")
	truth(t, scalar[*string](t, "", "select xml_path from fiscal_document where id = $1", docID) != nil, "the XML not kept")
	eq(t, s(t, api.get("/v1/fiscal-documents/"+docID+"/pdf", o).Expect(200), "fileName"), "nfe-1.pdf")
	// The cancellation: refused by the SEFAZ, then registered
	cancel := "/v1/fiscal-documents/" + docID + "/cancel"
	api.post(cancel, M{"reason": "Pode recusar este pedido"}, o).Problem(422, "fiscal_rejected")
	eq(t, s(t, api.post(cancel, M{"reason": "Venda lançada em duplicidade"}, o).Expect(200), "status"), "cancelling")
	eq(t, s(t, api.post("/v1/fiscal-documents/"+docID+"/refresh", M{}, o).Expect(200), "status"), "cancelled")
	// The next NF-e takes the next number
	again := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, again, "number"), "2")
}

func TestARejectedNFeGivesItsNumberAgain(t *testing.T) {
	api, _ := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	customer := buyer(api, o, "SP")
	// Without NCM the NF-e is not sent
	plain := stocked(api, o, "SEM", "10")
	body := saleBody(api, o, A{M{"productId": plain, "quantity": "1"}})
	body["customerId"], body["complete"] = customer, true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "pix"), "amount": "10.00"}}
	api.post("/v1/sales-orders/"+api.create(o, "/v1/sales-orders", body)+"/nfe", M{}, o).Problem(422, "fiscal_products")
	// Without a customer, neither
	body["customerId"] = nil
	api.post("/v1/sales-orders/"+api.create(o, "/v1/sales-orders", body)+"/nfe", M{}, o).Problem(422, "fiscal_customer_required")
	// Rejected by the SEFAZ (an NCM it does not know): the number 1 is given again
	wrong := fiscalProduct(api, o, "ERR", "10", "99999999")
	body["customerId"], body["items"] = customer, A{M{"productId": wrong, "quantity": "1"}}
	sale := api.create(o, "/v1/sales-orders", body)
	rejected := api.post("/v1/sales-orders/"+sale+"/nfe", M{}, o).Expect(202)
	eq(t, s(t, rejected, "status"), "rejected")
	eq(t, s(t, rejected, "number"), "1")
	eq(t, s(t, rejected, "messages[0].code"), "778")
	// Within the state, CFOP 5102; the payment exact, as it is
	good := fiscalProduct(api, o, "BOM", "10", "85444200")
	body["items"] = A{M{"productId": good, "quantity": "1"}}
	other := api.create(o, "/v1/sales-orders", body)
	doc := api.post("/v1/sales-orders/"+other+"/nfe", M{}, o).Expect(202)
	eq(t, s(t, doc, "number"), "1")
	// An open sale has no NF-e
	body["complete"] = false
	draft := api.create(o, "/v1/sales-orders", body)
	api.post("/v1/sales-orders/"+draft+"/nfe", M{}, o).Problem(409, "invalid_status")
	// The next new one takes 2
	body["complete"] = true
	eq(t, s(t, api.post("/v1/sales-orders/"+api.create(o, "/v1/sales-orders", body)+"/nfe", M{}, o).Expect(202), "number"), "2")
	eq(t, len(api.get("/v1/fiscal-documents?kind=nfe&status=rejected", o).Expect(200).([]any)), 1)
}

// trackedFiscal is a tracked product with its NCM and the lots of its stock
func trackedFiscal(api *API, o *Session, sku, tracking string, lots A) string {
	api.t.Helper()
	id := api.create(o, "/v1/products", M{"sku": sku, "name": "Produto " + sku, "unitId": api.unitID(o, "UN"),
		"salePrice": "10", "ncm": "30049099", "cstCsosn": "102", "tracking": tracking})
	quantity := 0
	for _, l := range lots {
		n, _ := strconv.Atoi(l.(M)["quantity"].(string))
		quantity += n
	}
	warehouse := s(api.t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "[0].id")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial", "items": A{M{"productId": id,
		"quantity": strconv.Itoa(quantity), "unitCost": "4", "lots": lots}}}, o).Expect(201)
	return id
}

func TestTheNFeSaysTheLotsAndSerialsOfItsItems(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	long := "LOTE-COM-NUMERO-MAIOR-QUE-20"
	lot := trackedFiscal(api, o, "VAC", "lot", A{
		M{"code": "L1", "quantity": "2", "expirationDate": "2027-06-30", "manufacturingDate": "2026-12-01"},
		M{"code": long, "quantity": "1", "expirationDate": "2027-01-31", "manufacturingDate": "2026-11-01"},
		M{"code": "L3", "quantity": "1", "expirationDate": "2027-03-31"}})
	serial := trackedFiscal(api, o, "CEL", "serial", A{M{"code": "SN1", "quantity": "1"}, M{"code": "SN2", "quantity": "1"}})
	plain := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	body := saleBody(api, o, A{
		M{"productId": lot, "quantity": "4", "lots": A{M{"code": "L1", "quantity": "2"}, M{"code": long, "quantity": "1"},
			M{"code": "L3", "quantity": "1"}}},
		M{"productId": serial, "quantity": "2", "lots": A{M{"code": "SN1", "quantity": "1"}, M{"code": "SN2", "quantity": "1"}}},
		M{"productId": plain, "quantity": "1"}})
	body["customerId"], body["complete"] = buyer(api, o, "SP"), true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "pix"), "amount": "79.90"}}
	sale := api.create(o, "/v1/sales-orders", body)
	api.post("/v1/sales-orders/"+sale+"/nfe", M{}, o).Expect(202)
	nfe := acbr.lastDPS()
	// The lots with both dates and a short number go in the rastro group; the others, in the text of the item
	eqJSON(t, at(nfe, "infNFe.det[0].prod.rastro"), `[{"nLote": "L1", "qLote": 2, "dFab": "2026-12-01", "dVal": "2027-06-30"}]`)
	eq(t, s(t, nfe, "infNFe.det[0].infAdProd"), "Lote "+long+" (1) val. 31/01/2027; Lote L3 (1) val. 31/03/2027")
	// A serial number is no lot: it goes in the text
	eq(t, at(nfe, "infNFe.det[1].prod.rastro"), nil)
	eq(t, s(t, nfe, "infNFe.det[1].infAdProd"), "Nº de série SN1, SN2")
	eq(t, at(nfe, "infNFe.det[2].prod.rastro"), nil)
	eq(t, at(nfe, "infNFe.det[2].infAdProd"), nil)
}
