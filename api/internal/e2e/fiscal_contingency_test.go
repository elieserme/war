package e2e_test

// The NFC-e in contingência off-line (11 §14.6): the PDV with a series of its own, the nota it
// numbered and printed without the internet, taken with its key, and sent again with the same key
// after a rejection

import (
	"fmt"
	"strings"
	"testing"
	"time"

	"github.com/google/uuid"

	"decisao/internal/fiscal"
)

// contingencyKey is the access key of an NFC-e off-line in São Paulo (35), as the PDV makes it
func contingencyKey(cnpj string, issued time.Time, series, number int, code string) string {
	brt := time.FixedZone("BRT", -3*3600)
	base := fmt.Sprintf("35%s%s65%03d%09d9%s", issued.In(brt).Format("0601"), cnpj, series, number, code)
	sum, weight := 0, 2
	for i := len(base) - 1; i >= 0; i-- {
		sum += int(base[i]-'0') * weight
		if weight++; weight > 9 {
			weight = 2
		}
	}
	digit := 0
	if rest := sum % 11; rest > 1 {
		digit = 11 - rest
	}
	return fmt.Sprintf("%s%d", base, digit)
}

func TestAPDVIssuesTheNFCeInContingency(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true}}, o).Expect(200)
	product := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	// The PDV gets the first series free (1 is the one of the API); not available before the
	// state's addresses are known from an NFC-e online
	pdv := uuid.NewString()
	api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": " "}, o).Invalid("name")
	first := api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(201)
	eqJSON(t, at(first, "series"), `2`)
	eqJSON(t, at(first, "nextNumber"), `1`)
	eqJSON(t, at(first, "available"), `false`)
	truth(t, strings.Contains(s(t, first, "reason"), "online"), first)
	again := api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1 (frente)"}, o).Expect(200)
	eqJSON(t, at(again, "series"), `2`)
	eq(t, s(t, again, "name"), "Caixa 1 (frente)")
	eqJSON(t, at(api.put("/v1/fiscal/nfce-stations/"+uuid.NewString(), M{"name": "Caixa 2"}, o).Expect(201), "series"), `3`)
	eq(t, size(t, api.get("/v1/fiscal/nfce-stations", o).Expect(200)), 2)
	// The series of a PDV is not the one of the API
	api.put("/v1/fiscal/settings", M{"nfce": M{"series": 2}}, o).Invalid("nfce.series")
	// An NFC-e online brings the addresses of the state
	online := counterSale(api, o, product, "pos", nil)
	api.post("/v1/sales-orders/"+online+"/nfce", M{}, o).Expect(202)
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	ready := api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(200)
	eqJSON(t, at(ready, "available"), `true`)
	eq(t, s(t, ready, "qrCodeUrl"), "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode")
	eq(t, s(t, ready, "consultUrl"), "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta")
	eqJSON(t, at(ready, "ufCode"), `35`)
	eq(t, s(t, ready, "cnpj"), o.CompanyID)
	eq(t, s(t, ready, "environment"), "homologacao")

	// The sale off-line: the PDV numbered it, made the key and printed the DANFE
	sale := counterSale(api, o, product, "desktop", nil)
	issued := time.Now().Add(-time.Hour).Truncate(time.Second)
	key := contingencyKey(o.CompanyID, issued, 2, 1, "12345678")
	qr := "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=" + key + "|3|2|" + issued.Format("02") + "|44.80|||c2lnbmF0dXJl"
	cont := M{"station": pdv, "number": 1, "code": "12345678", "issuedAt": issued.Format(time.RFC3339),
		"enteredAt": issued.Add(-time.Minute).Format(time.RFC3339), "reason": "Sem conexão com a internet no caixa",
		"accessKey": key, "qrCode": qr}
	issue := "/v1/sales-orders/" + sale + "/nfce"
	with := func(name string, value any) M {
		c := M{}
		for k, v := range cont {
			c[k] = v
		}
		c[name] = value
		return M{"contingency": c}
	}
	api.post(issue, with("reason", "Sem rede"), o).Invalid("contingency.reason")
	api.post(issue, with("code", "1234"), o).Invalid("contingency.code")
	api.post(issue, with("station", uuid.NewString()), o).Invalid("contingency.station")
	api.post(issue, with("issuedAt", time.Now().Add(time.Hour).Format(time.RFC3339)), o).Invalid("contingency.issuedAt")
	wrong := contingencyKey(o.CompanyID, issued, 2, 2, "12345678")
	mismatch := with("accessKey", wrong)
	mismatch["contingency"].(M)["qrCode"] = strings.Replace(qr, key, wrong, 1)
	api.post(issue, mismatch, o).Problem(422, "fiscal_contingency_key")
	api.post("/v1/sales-orders/"+sale+"/nfe", M{"contingency": cont}, o).Invalid("contingency")
	doc := api.post(issue, M{"contingency": cont}, o).Expect(202)
	eq(t, s(t, doc, "series"), "2")
	eq(t, s(t, doc, "number"), "1")
	eq(t, s(t, doc, "accessKey"), key)
	eqJSON(t, at(doc, "contingency"), `true`)
	body := acbr.lastDPS()
	eq(t, s(t, body, "infNFe.Id"), "NFe"+key)
	eqJSON(t, at(body, "infNFe.ide.tpEmis"), `9`)
	eq(t, s(t, body, "infNFe.ide.cNF"), "12345678")
	eqJSON(t, at(body, "infNFe.ide.serie"), `2`)
	eqJSON(t, at(body, "infNFe.ide.nNF"), `1`)
	eq(t, s(t, body, "infNFe.ide.xJust"), "Sem conexão com a internet no caixa")
	brt := time.FixedZone("BRT", -3*3600)
	eq(t, s(t, body, "infNFe.ide.dhEmi"), issued.In(brt).Format("2006-01-02T15:04:05-07:00"))
	eq(t, s(t, body, "infNFe.ide.dhCont"), issued.Add(-time.Minute).In(brt).Format("2006-01-02T15:04:05-07:00"))
	eq(t, s(t, body, "infNFeSupl.qrCode"), qr)
	eq(t, s(t, body, "infNFeSupl.urlChave"), "https://www.homologacao.nfce.fazenda.sp.gov.br/consulta")
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	authorized := api.get("/v1/fiscal-documents/"+s(t, doc, "id"), o).Expect(200)
	eq(t, s(t, authorized, "status"), "authorized")
	eq(t, s(t, authorized, "accessKey"), key)
	eqJSON(t, at(authorized, "messages"), `[{"code": "100", "description": "Autorizado o uso da NF-e", "correction": null}]`)
	eqJSON(t, at(api.get("/v1/sales-orders/"+sale+"/print", o).Expect(200), "nfce.contingency"), `true`)
	eqJSON(t, at(api.get("/v1/sales-orders/"+online+"/print", o).Expect(200), "nfce.contingency"), `false`)
	// The next number of the PDV, and its number is not taken twice
	eqJSON(t, at(api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(200), "nextNumber"), `2`)
	other := counterSale(api, o, product, "desktop", nil)
	api.post("/v1/sales-orders/"+other+"/nfce", M{"contingency": cont}, o).Problem(409, "fiscal_number_used")
}

func TestAnNFCeInContingencyRejectedKeepsItsKey(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true}}, o).Expect(200)
	pdv := uuid.NewString()
	api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(201)
	// The SEFAZ rejects the NCM
	product := fiscalProduct(api, o, "CABO", "19.90", "99999999")
	sale := counterSale(api, o, product, "desktop", nil)
	issued := time.Now().Add(-time.Hour).Truncate(time.Second)
	key := contingencyKey(o.CompanyID, issued, 2, 7, "87654321")
	cont := M{"station": pdv, "number": 7, "code": "87654321", "issuedAt": issued.Format(time.RFC3339),
		"enteredAt": issued.Format(time.RFC3339), "reason": "Sem conexão com a internet no caixa", "accessKey": key,
		"qrCode": "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=" + key + "|3|2|01|44.80|||assinatura"}
	issue := "/v1/sales-orders/" + sale + "/nfce"
	eq(t, s(t, api.post(issue, M{"contingency": cont}, o).Expect(202), "status"), "rejected")
	// Issued again (the registration fixed), the same number and key, as printed
	doc := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, doc, "number"), "7")
	eq(t, s(t, doc, "series"), "2")
	eq(t, s(t, doc, "accessKey"), key)
	eqJSON(t, at(doc, "contingency"), `true`)
	eq(t, s(t, acbr.lastDPS(), "infNFe.Id"), "NFe"+key)
	eqJSON(t, at(acbr.lastDPS(), "infNFe.ide.tpEmis"), `9`)
}

func TestANumberThePDVDiscardedIsInutilized(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	api.nfeCompany(o)
	api.put("/v1/fiscal/settings", M{"nfce": M{"enabled": true}}, o).Expect(200)
	pdv := uuid.NewString()
	api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(201)
	discard := "/v1/fiscal/nfce-stations/" + pdv + "/discards"
	api.post(discard, M{"environment": "teste", "number": 3}, o).Invalid("environment")
	api.post(discard, M{"environment": "homologacao", "number": 0}, o).Invalid("number")
	api.post("/v1/fiscal/nfce-stations/"+uuid.NewString()+"/discards", M{"environment": "homologacao", "number": 3}, o).
		Problem(404, "not_found")

	// The sale with the nota 3 was discarded on the PDV: the number is inutilized at once
	ev := api.post(discard, M{"environment": "homologacao", "number": 3}, o).Expect(201)
	eq(t, s(t, ev, "status"), "pending")
	eqJSON(t, acbr.lastDPS(), `{"ambiente": "homologacao", "cnpj": "`+o.CompanyID+`", "ano": `+
		fmt.Sprint(time.Now().Year()%100)+`, "serie": 2, "numero_inicial": 3, "numero_final": 3,
		"justificativa": "NFC-e descartada no PDV Caixa 1 sem enviar a venda"}`)
	// Asked again (the answer lost): the same inutilização
	again := api.post(discard, M{"environment": "homologacao", "number": 3}, o).Expect(200)
	eq(t, s(t, again, "id"), s(t, ev, "id"))
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	list := api.get("/v1/fiscal/inutilizations", o).Expect(200)
	eq(t, size(t, list), 1)
	eq(t, s(t, list, "[0].status"), "registered")
	eq(t, s(t, list, "[0].model"), "nfce")
	eqJSON(t, at(list, "[0].series"), `2`)
	// The PDV goes on after it
	eqJSON(t, at(api.put("/v1/fiscal/nfce-stations/"+pdv, M{"name": "Caixa 1"}, o).Expect(200), "nextNumber"), `4`)

	// A number of a nota the API has (the sale arrived, the answer to the PDV was lost): kept
	product := fiscalProduct(api, o, "CABO", "19.90", "85444200")
	sale := counterSale(api, o, product, "desktop", nil)
	issued := time.Now().Add(-time.Hour).Truncate(time.Second)
	key := contingencyKey(o.CompanyID, issued, 2, 5, "12345678")
	api.post("/v1/sales-orders/"+sale+"/nfce", M{"contingency": M{"station": pdv, "number": 5, "code": "12345678",
		"issuedAt": issued.Format(time.RFC3339), "enteredAt": issued.Format(time.RFC3339),
		"reason": "Sem conexão com a internet no caixa", "accessKey": key,
		"qrCode": "https://www.homologacao.nfce.fazenda.sp.gov.br/qrcode?p=" + key + "|3|2|01|19.90|||assinatura"}}, o).Expect(202)
	api.post(discard, M{"environment": "homologacao", "number": 5}, o).Problem(409, "fiscal_number_used")
	eq(t, size(t, api.get("/v1/fiscal/inutilizations", o).Expect(200)), 1)
	// Of another company: not found
	b := api.signup("Loja B")
	api.post(discard, M{"environment": "homologacao", "number": 4}, b).Problem(404, "not_found")
}
