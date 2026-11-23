package e2e_test

import (
	"testing"
)

// The national service list (11 §11.2): searched by the code or the words, the code of a service
// checked in it, kept on the item of the order and sent in the NFS-e
func TestTheServiceCodesComeFromTheNationalList(t *testing.T) {
	api, acbr := fiscalAPI(t)
	o := api.signup("Loja A")
	api.get("/v1/utils/service-codes", nil).Expect(401)
	first := api.get("/v1/utils/service-codes", o).Expect(200)
	eq(t, len(first.([]any)), 20)
	eq(t, s(t, first, "[0].code"), "010101")
	eq(t, s(t, first, "[0].item"), "Serviços de Informática e congêneres")
	eqList(t, all(t, api.get("/v1/utils/service-codes?q=14.0", o).Expect(200), "code"),
		"140101", "140201", "140301", "140401", "140501", "140601", "140701", "140801", "140901")
	found := api.get("/v1/utils/service-codes?q=assistencia+tecnica", o).Expect(200)
	truth(t, len(found.([]any)) >= 1 && s(t, found, "[0].code") == "140201", "assistência técnica: ", found)
	eq(t, s(t, api.get("/v1/utils/service-codes/14.02.01", o).Expect(200), "description"), "Assistência técnica.")
	api.get("/v1/utils/service-codes/999999", o).Problem(404, "not_found")

	// The service: a code of the list, kept with 6 digits
	service := M{"sku": "AT", "name": "Assistência técnica", "kind": "service", "unitId": api.unitID(o, "HR"),
		"salePrice": "80", "serviceCode": "123456"}
	api.post("/v1/products", service, o).Invalid("serviceCode")
	service["serviceCode"] = "14.02.01"
	product := api.post("/v1/products", service, o).Expect(201)
	eq(t, s(t, product, "serviceCode"), "140201")
	work := s(t, product, "id")
	api.fiscalCompany(o, "São Paulo", "3550308", "SP")
	api.put("/v1/fiscal/settings", M{"nfse": M{"nationalCode": "123456"}}, o).Invalid("nfse.nationalCode")

	// The order keeps the code of the service when the item is saved
	api.nfseCompany(o)
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, buyer(api, o, "SP"), A{
		M{"productId": part(api, o), "quantity": "1"}, M{"productId": work, "quantity": "1"}}))
	order := api.get("/v1/service-orders/"+id, o).Expect(200)
	eqJSON(t, at(order, "items[0].serviceCode"), `null`)
	eq(t, s(t, order, "items[1].serviceCode"), "140201")
	service["serviceCode"] = "14.01.01"
	api.put("/v1/products/"+work, service, o).Expect(204)
	eq(t, s(t, api.get("/v1/service-orders/"+id, o).Expect(200), "items[1].serviceCode"), "140201")
	moveTo(api, o, id, "in_progress", 200)
	act(api, o, id, "complete", M{"solution": "Feito"}).Expect(200)
	api.post("/v1/service-orders/"+id+"/nfse", M{}, o).Expect(202)
	eq(t, s(t, acbr.lastDPS(), "infDPS.serv.cServ.cTribNac"), "140201")
}
