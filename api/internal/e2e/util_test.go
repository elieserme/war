package e2e_test

// /utils (04 §13) against the stubs, and /enums

import "testing"

func TestTheCEPIsLookedUpWithAFallback(t *testing.T) {
	api := start(t)
	cep := api.get("/v1/utils/cep/01310-100", nil).Expect(200)
	eq(t, s(t, cep, "zipCode"), "01310100")
	eq(t, s(t, cep, "street"), "Avenida Paulista")
	eq(t, s(t, cep, "district"), "Bela Vista")
	eq(t, s(t, cep, "city"), "São Paulo")
	eq(t, s(t, cep, "cityIbgeCode"), "3550308")
	eq(t, s(t, cep, "state"), "SP")
	// BrasilAPI fails: ViaCEP answers
	cep = api.get("/v1/utils/cep/99999999", nil).Expect(200)
	eq(t, s(t, cep, "zipCode"), "99999999")
	eq(t, s(t, cep, "city"), "Curitiba")
	api.get("/v1/utils/cep/00000000", nil).Problem(404, "not_found")
	eqList(t, fieldErrors(t, api.get("/v1/utils/cep/123", nil).Expect(422))["cep"], "deve ser um CEP de 8 dígitos")
}

func TestTheCNPJIsLookedUpAndCached(t *testing.T) {
	api := start(t)
	for range 2 {
		cnpj := api.get("/v1/utils/cnpj/19131243000197", nil).Expect(200)
		eq(t, s(t, cnpj, "legalName"), "EMPRESA TESTE LTDA")
		eq(t, s(t, cnpj, "tradeName"), "TESTE")
		eq(t, s(t, cnpj, "status"), "ATIVA")
		eq(t, s(t, cnpj, "openedAt"), "2013-10-03")
		eq(t, s(t, cnpj, "cnae.code"), "9430800")
		eq(t, s(t, cnpj, "phone"), "1123456789")
		eq(t, s(t, cnpj, "address.street"), "AVENIDA PAULISTA")
		eq(t, s(t, cnpj, "address.cityIbgeCode"), "3550308")
	}
	eq(t, api.cnpjCalls.Load(), int64(1))
	api.get("/v1/utils/cnpj/11222333000181", nil).Expect(404)
	api.get("/v1/utils/cnpj/11111111111111", nil).Expect(422)
}

func TestCitiesAndBanksNeedASession(t *testing.T) {
	api := start(t)
	api.get("/v1/utils/banks", nil).Expect(401)
	api.get("/v1/utils/ibge/cities?state=AC", nil).Expect(401)
	owner := api.signup("Loja A")
	cities := api.get("/v1/utils/ibge/cities?state=ac", owner).Expect(200)
	eqList(t, all(t, cities, "name"), "Acrelândia", "Rio Branco")
	eq(t, s(t, cities, "[1].ibgeCode"), "1200401")
	api.get("/v1/utils/ibge/cities?state=XX", owner).Expect(422)
	eqList(t, all(t, api.get("/v1/utils/banks", owner).Expect(200), "code"), "001", "104")
}

func TestEnumsHaveLabels(t *testing.T) {
	api := start(t)
	api.get("/v1/enums", nil).Expect(401)
	owner := api.signup("Loja A")
	enums := api.get("/v1/enums", owner).Expect(200)
	_, ok := at(enums, "paymentMethodKind").([]any)
	truth(t, ok, "paymentMethodKind")
	eq(t, s(t, find(t, at(enums, "personType"), "value", "individual"), "label"), "Pessoa física")
	eq(t, len(arr(t, at(enums, "state"))), 27)
}
