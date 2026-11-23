package e2e_test

import (
	"strings"
	"testing"
	"time"

	"decisao/internal/fiscal"
)

// The payments of the delivery are kept, and the parts of a delivered order get an NF-e
// (11 §11.1): the share of the parts in the discount and the other expenses of the order, the
// payments in proportion to the nota.
func TestThePartsOfADeliveredOrderGetAnNFe(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	openCash(api, o, "0")
	cable, work := fiscalProduct(api, o, "CABO", "19.90", "85444200"), labor(api, o)
	customer := buyer(api, o, "SP")
	body := serviceOrder(api, o, customer, A{M{"productId": cable, "quantity": "2"},
		M{"productId": work, "quantity": "1.5"}})
	// 39.80 of parts and 120 of labor, 17 of discount and 5 of other expenses: 147.80
	body["discountAmount"], body["otherAmount"] = "17", "5"
	id := api.create(o, "/v1/service-orders", body)
	moveTo(api, o, id, "in_progress", 200)
	act(api, o, id, "complete", M{"solution": "Troca do cabo"}).Expect(200)
	issue := "/v1/service-orders/" + id + "/nfe"
	api.nfeCompany(o)
	api.post(issue, M{}, o).Problem(409, "invalid_status")

	delivered := act(api, o, id, "deliver", M{"payments": A{
		M{"paymentMethodId": methodID(api, o, "pix"), "amount": "100", "authorizationCode": "E123"},
		M{"paymentMethodId": methodID(api, o, "cash"), "amount": "47.80", "receivedAmount": "50"},
	}}).Expect(200)
	eq(t, len(at(delivered, "payments").([]any)), 2)
	eq(t, s(t, delivered, "payments[0].paymentMethodKind"), "pix")
	eq(t, s(t, delivered, "payments[0].amount"), "100.00")
	eq(t, s(t, delivered, "payments[0].authorizationCode"), "E123")
	eq(t, s(t, delivered, "payments[1].receivedAmount"), "50.00")
	eq(t, len(at(api.get("/v1/service-orders?q="+s(t, delivered, "code"), o).Expect(200), "[0].payments").([]any)), 2)

	doc := api.post(issue, M{}, o).Expect(202)
	eq(t, s(t, doc, "kind"), "nfe")
	eq(t, s(t, doc, "sourceType"), "service_order")
	eq(t, s(t, doc, "number"), "1")
	// 39.80 − 4.23 (17 less the 12.77 of the labor) + 1.25 (5 less 3.75)
	eq(t, s(t, doc, "amount"), "36.82")
	nfe := acbr.lastDPS()
	eq(t, len(at(nfe, "infNFe.det").([]any)), 1)
	eq(t, s(t, nfe, "infNFe.det[0].prod.cProd"), "CABO")
	eq(t, s(t, nfe, "infNFe.det[0].prod.CFOP"), "5102")
	eq(t, s(t, nfe, "infNFe.det[0].prod.uCom"), "UN")
	eqJSON(t, at(nfe, "infNFe.det[0].prod.vDesc"), `4.23`)
	eqJSON(t, at(nfe, "infNFe.det[0].prod.vOutro"), `1.25`)
	eqJSON(t, at(nfe, "infNFe.total.ICMSTot.vNF"), `36.82`)
	eqJSON(t, at(nfe, "infNFe.ide.indPres"), `1`)
	eqJSON(t, at(nfe, "infNFe.ide.idDest"), `1`)
	// The payments of the order in proportion: 100 and 47.80 of 147.80 on 36.82, no change
	eqJSON(t, at(nfe, "infNFe.pag"), `{"detPag": [{"indPag": 0, "tPag": "17", "vPag": 24.91, "card": {"tpIntegra": 2, "cAut": "E123"}},
		{"indPag": 0, "tPag": "01", "vPag": 11.91}]}`)
	truth(t, strings.Contains(s(t, nfe, "infNFe.infAdic.infCpl"), "OS "+s(t, delivered, "code")), "infCpl")
	api.post(issue, M{}, o).Problem(409, "fiscal_document_exists")
	// The NFS-e of the labor still goes: one live nota of each kind
	api.put("/v1/fiscal/settings", M{"nfse": M{"enabled": true, "nationalCode": "14.01.01", "issRate": "2"}}, o).Expect(200)
	eq(t, s(t, api.post("/v1/service-orders/"+id+"/nfse", M{}, o).Expect(202), "kind"), "nfse")
	if _, err := fiscal.Poll(t.Context(), api.app, time.Now().Add(time.Minute)); err != nil {
		t.Fatal(err)
	}
	eq(t, s(t, api.get("/v1/fiscal-documents/"+s(t, doc, "id"), o).Expect(200), "status"), "authorized")

	// An order of labor only has no NF-e
	only := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer, A{M{"productId": work, "quantity": "1"}}))
	moveTo(api, o, only, "in_progress", 200)
	act(api, o, only, "complete", M{"solution": "Feito"}).Expect(200)
	act(api, o, only, "deliver", M{"payments": A{M{"paymentMethodId": methodID(api, o, "pix"), "amount": "80"}}}).Expect(200)
	api.post("/v1/service-orders/"+only+"/nfe", M{}, o).Problem(422, "fiscal_no_products")
	// Another company does not see the order
	api.post(issue, M{}, api.signup("Loja B")).Problem(404, "not_found")
}
