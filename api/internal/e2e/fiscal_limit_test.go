package e2e_test

import (
	"testing"
)

// The notas a month of the plan (11 §11.3): every nota created in the month counts, a refused one
// too; at the limit 409 plan_limit; the notas of the month before do not count
func TestThePlanLimitsTheNotasOfTheMonth(t *testing.T) {
	api, _ := fiscalAPI(t)
	op, _ := api.operator()
	body := M{"code": "e2e-" + unique(), "name": "Notas", "price": "29.90", "maxFiscalDocuments": 0}
	api.post("/v1/platform/plans", body, op).Invalid("maxFiscalDocuments")
	body["maxFiscalDocuments"] = 2
	plan := api.post("/v1/platform/plans", body, op).Expect(201)
	eqJSON(t, at(plan, "maxFiscalDocuments"), "2")
	o := api.signup("Loja A")
	api.post("/v1/platform/companies/"+o.CompanyID+"/subscription/plan", M{"planId": s(t, plan, "id")}, op).Expect(200)
	sub := api.get("/v1/billing/subscription", o).Expect(200)
	eqJSON(t, at(sub, "plan.maxFiscalDocuments"), "2")
	eqJSON(t, at(sub, "usage.fiscalDocuments"), "0")

	api.nfseCompany(o)
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Carlos Souza", "document": "52998224725",
		"addresses": A{M{"street": "Rua Augusta", "number": "500", "district": "Consolação", "city": "São Paulo",
			"cityIbgeCode": "3550308", "state": "SP", "zipCode": "01304000"}}})
	work := labor(api, o)
	order := func() string {
		id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer, A{M{"productId": work, "quantity": "1"}}))
		moveTo(api, o, id, "in_progress", 200)
		act(api, o, id, "complete", M{"solution": "Feito"}).Expect(200)
		return id
	}
	first, second, third := order(), order(), order()
	api.post("/v1/service-orders/"+first+"/nfse", M{}, o).Expect(202)
	// Refused by the ACBr API: it is spent too
	api.put("/v1/fiscal/settings", M{"nfse": M{"nationalCode": "99.01.01"}}, o).Expect(200)
	eq(t, s(t, api.post("/v1/service-orders/"+second+"/nfse", M{}, o).Expect(202), "status"), "error")
	api.put("/v1/fiscal/settings", M{"nfse": M{"nationalCode": "14.01.01"}}, o).Expect(200)
	eqJSON(t, at(api.get("/v1/billing/subscription", o).Expect(200), "usage.fiscalDocuments"), "2")
	limit := api.post("/v1/service-orders/"+third+"/nfse", M{}, o).Problem(409, "plan_limit")
	eq(t, s(t, limit, "detail"), "O plano Notas permite 2 notas por mês. Troque de plano em Configurações > Assinatura.")
	api.post("/v1/service-orders/"+second+"/nfse", M{}, o).Problem(409, "plan_limit")
	// Reading them again does not count
	list := api.get("/v1/fiscal-documents?sourceId="+first, o).Expect(200)
	api.post("/v1/fiscal-documents/"+s(t, list, "[0].id")+"/refresh", M{}, o).Expect(200)

	// The notas of the month before do not count
	exec(t, "", "update fiscal_document set created_at = created_at - interval '40 days' where tenant_id = $1", o.CompanyID)
	eqJSON(t, at(api.get("/v1/billing/subscription", o).Expect(200), "usage.fiscalDocuments"), "0")
	api.post("/v1/service-orders/"+third+"/nfse", M{}, o).Expect(202)
	eqJSON(t, at(api.get("/v1/billing/subscription", o).Expect(200), "usage.fiscalDocuments"), "1")
}
