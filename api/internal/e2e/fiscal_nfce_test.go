package e2e_test

// The NFC-e of a sale at the counter (11 §14): the settings with the CSC, the nota of the
// consumer, its numbering apart from the NF-e, the QR code for the coupon and the inutilização

import (
	"strings"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

func TestTheNFCeSettingsGoToTheACBrAPI(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	settings := api.get("/v1/fiscal/settings", o).Expect(200)
	eqJSON(t, at(settings, "nfce"), `{"enabled": false, "environment": "homologacao", "series": 1,
		"nextNumberHomologacao": 1, "nextNumberProducao": 1, "cscId": null, "cscSet": false}`)
	api.nfeCompany(o)
	// The CSC: the id and the code together; the code is kept sealed and never answered
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true, "cscId": 1}}, o).Invalid("nfce.csc")
	api.put("/v1/fiscal/settings", M{"nfce": M{"cscId": 0, "csc": "X"}}, o).Invalid("nfce.cscId")
	saved := api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true, "series": 2, "cscId": 1,
		"csc": "A1B2C3D4-E5F6-4747-8888-999900001111"}}, o).Expect(200)
	eqJSON(t, at(saved, "nfce"), `{"enabled": true, "environment": "homologacao", "series": 2,
		"nextNumberHomologacao": 1, "nextNumberProducao": 1, "cscId": 1, "cscSet": true}`)
	truth(t, !strings.Contains(scalar[string](t, "", "select nfce_csc_sealed from fiscal_settings where tenant_id = $1",
		o.CompanyID), "A1B2C3D4"), "the CSC not sealed")
	eqJSON(t, acbr.get(acbr.nfce, o.CompanyID), `{"CRT": 1, "ambiente": "homologacao",
		"sefaz": {"id_csc": 1, "csc": "A1B2C3D4-E5F6-4747-8888-999900001111"}}`)
	// Without the CSC, the QR code of version 3
	cleared := api.put("/v1/fiscal/settings", M{"nfce": M{"csc": ""}}, o).Expect(200)
	eqJSON(t, at(cleared, "nfce.cscId"), `null`)
	eqJSON(t, at(acbr.get(acbr.nfce, o.CompanyID), "sefaz"), `{"id_csc": 0, "csc": ""}`)
	// Production is confirmed
	api.put("/v1/fiscal/settings", M{"nfce": M{"environment": "producao"}}, o).Invalid("confirmProduction")
}

// counterSale is a completed sale of the product (2 × 19.90) at the channel, 5 of freight, paid
// in cash (44.80, 50 given)
func counterSale(api *API, o *Session, product, channel string, customer any) string {
	api.t.Helper()
	body := saleBody(api, o, A{M{"productId": product, "quantity": "2"}})
	body["channel"], body["customerId"], body["freightAmount"], body["complete"] = channel, customer, "5", true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "44.80", "receivedAmount": "50"}}
	return api.create(o, "/v1/sales-orders", body)
}

func TestAnNFCeIsIssuedFromASaleAtTheCounter(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	product := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	sale := counterSale(api, o, product, "pos", nil)
	issue := "/v1/sales-orders/" + sale + "/nfce"
	eqJSON(t, at(api.get("/v1/sales-orders/"+sale+"/print", o).Expect(200), "nfce"), `null`)
	api.nfeCompany(o)
	api.post(issue, M{}, o).Problem(422, "fiscal_not_ready")
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true}}, o).Expect(200)
	doc := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, doc, "kind"), "nfce")
	eq(t, s(t, doc, "status"), "pending")
	eq(t, s(t, doc, "series"), "1")
	eq(t, s(t, doc, "number"), "1")
	eq(t, s(t, doc, "amount"), "44.80")
	eqJSON(t, at(doc, "customerName"), `null`)
	docID := s(t, doc, "id")
	body := acbr.lastDPS()
	eqJSON(t, at(body, "infNFe.ide.mod"), `65`)
	eqJSON(t, at(body, "infNFe.ide.tpImp"), `4`)
	eqJSON(t, at(body, "infNFe.ide.indFinal"), `1`)
	eqJSON(t, at(body, "infNFe.ide.indPres"), `1`)
	eqJSON(t, at(body, "infNFe.ide.idDest"), `1`)
	eq(t, at(body, "infNFe.ide.indIntermed"), nil)
	// The consumer not identified: no dest
	eq(t, at(body, "infNFe.dest"), nil)
	// In homologação, the first item has the text the SEFAZ requires
	eq(t, s(t, body, "infNFe.det[0].prod.xProd"), "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL")
	eq(t, s(t, body, "infNFe.det[0].prod.CFOP"), "5102")
	// The freight goes with the other expenses
	eq(t, at(body, "infNFe.det[0].prod.vFrete"), nil)
	eqJSON(t, at(body, "infNFe.det[0].prod.vOutro"), `5`)
	eqJSON(t, at(body, "infNFe.total.ICMSTot.vFrete"), `0`)
	eqJSON(t, at(body, "infNFe.total.ICMSTot.vNF"), `44.8`)
	eqJSON(t, at(body, "infNFe.transp.modFrete"), `9`)
	eqJSON(t, at(body, "infNFe.pag"), `{"detPag": [{"indPag": 0, "tPag": "01", "vPag": 50}], "vTroco": 5.2}`)
	// One nota of goods per sale
	api.post(issue, M{}, o).Problem(409, "fiscal_document_exists")
	api.put("/v1/fiscal/settings", M{"nfe": M{"enabled": true}}, o).Expect(200)
	api.post("/v1/sales-orders/"+sale+"/nfe", M{}, o).Problem(409, "fiscal_document_exists")
	// Authorized: the QR code and the consultation from its XML, for the coupon
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	authorized := api.get("/v1/fiscal-documents/"+docID, o).Expect(200)
	eq(t, s(t, authorized, "status"), "authorized")
	eq(t, s(t, authorized, "accessKey"), "35261112345678000195650010000000011000000017")
	truth(t, strings.HasPrefix(s(t, authorized, "qrCode"), "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p="), authorized)
	eq(t, s(t, authorized, "consultUrl"), "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta")
	eq(t, s(t, api.get("/v1/fiscal-documents/"+docID+"/pdf", o).Expect(200), "fileName"), "nfce-1.pdf")
	// The coupon of the sale prints it
	printed := at(api.get("/v1/sales-orders/"+sale+"/print", o).Expect(200), "nfce")
	eq(t, s(t, printed, "number"), "1")
	eq(t, s(t, printed, "accessKey"), "35261112345678000195650010000000011000000017")
	eq(t, s(t, printed, "consultUrl"), "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta")
	eq(t, s(t, printed, "environment"), "homologacao")
	api.post("/v1/fiscal-documents/"+docID+"/email", M{"emails": A{"ana@cliente.com.br"}}, o).Expect(204)
	eq(t, size(t, api.get("/v1/fiscal-documents?kind=nfce", o).Expect(200)), 1)
	// No carta de correção
	api.post("/v1/fiscal-documents/"+docID+"/correction", M{"text": "Correção da descrição do produto vendido"}, o).
		Problem(422, "fiscal_correction_nfce")
	// The cancellation, then another NFC-e takes the next number of its own numbering
	eq(t, s(t, api.post("/v1/fiscal-documents/"+docID+"/cancel", M{"reason": "Venda lançada em duplicidade"}, o).Expect(200),
		"status"), "cancelling")
	eq(t, s(t, api.post("/v1/fiscal-documents/"+docID+"/refresh", M{}, o).Expect(200), "status"), "cancelled")
	again := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, again, "number"), "2")
	// The NF-e has its own numbering
	other := counterSale(api, o, product, "counter", buyer(api, o, "SP"))
	eq(t, s(t, api.post("/v1/sales-orders/"+other+"/nfe", M{}, o).Expect(202), "number"), "1")
}

func TestTheNFCeNamesTheConsumerAndRefusesASaleNotPresent(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true}}, o).Expect(200)
	product := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	// The customer with its CPF: in homologação, the name the SEFAZ requires; never a contributor
	sale := counterSale(api, o, product, "field", buyer(api, o, "RJ"))
	doc := api.post("/v1/sales-orders/"+sale+"/nfce", M{}, o).Expect(202)
	eq(t, s(t, doc, "customerName"), "Ana Lima")
	body := acbr.lastDPS()
	eq(t, s(t, body, "infNFe.dest.CPF"), "52998224725")
	eq(t, s(t, body, "infNFe.dest.xNome"), "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL")
	eqJSON(t, at(body, "infNFe.dest.indIEDest"), `9`)
	eq(t, s(t, body, "infNFe.dest.enderDest.UF"), "RJ")
	// Out of the store: presencial fora do estabelecimento, within the state all the same
	eqJSON(t, at(body, "infNFe.ide.indPres"), `5`)
	eqJSON(t, at(body, "infNFe.ide.idDest"), `1`)
	eq(t, s(t, body, "infNFe.det[0].prod.CFOP"), "5102")
	// A sale online has no NFC-e
	online := counterSale(api, o, product, "online", nil)
	api.post("/v1/sales-orders/"+online+"/nfce", M{}, o).Problem(422, "fiscal_nfce_channel")
}

func TestTheNumbersOfTheNFCeAreInutilizedApart(t *testing.T) {
	api, _ := fiscalAPI(t)
	o := api.signup("Loja A")
	api.nfeCompany(o)
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true, "nextNumberHomologacao": 10}}, o).Expect(200)
	reason := "Números pulados na troca do sistema"
	// The NF-e has used none yet; the NFC-e is at 10
	api.post("/v1/fiscal/inutilizations", M{"start": 5, "end": 9, "reason": reason}, o).Invalid("end")
	api.post("/v1/fiscal/inutilizations", M{"model": "nfse", "start": 5, "end": 9, "reason": reason}, o).Invalid("model")
	created := api.post("/v1/fiscal/inutilizations", M{"model": "nfce", "start": 5, "end": 9, "reason": reason}, o).Expect(201)
	eq(t, s(t, created, "model"), "nfce")
	eq(t, s(t, created, "status"), "pending")
	api.post("/v1/fiscal/inutilizations", M{"model": "nfce", "start": 9, "end": 9, "reason": reason}, o).Invalid("start")
	eq(t, s(t, api.get("/v1/fiscal/inutilizations", o).Expect(200), "[0].model"), "nfce")
}
