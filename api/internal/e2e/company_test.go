package e2e_test

import "testing"

// The company of the token: read with company.read, edited whole with company.update; the CNPJ
// never changes, and a field left out is emptied
func TestTheCompanyIsReadAndEditedWithoutItsCNPJ(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	company := api.get("/v1/companies/current", o).Expect(200)
	cnpj := s(t, company, "cnpj")
	eq(t, s(t, company, "tradeName"), "Loja A")
	edited := api.put("/v1/companies/current", M{
		"cnpj": "11222333000181", "legalName": " Loja A Ltda ", "tradeName": "Loja Nova", "taxRegime": "lucro_presumido",
		"email": " CONTATO@LOJA.COM.BR ", "phone": "11999990000", "zipCode": "01001000", "street": "Praça da Sé",
		"number": "1", "district": "Sé", "city": "São Paulo", "cityIbgeCode": "3550308", "state": "sp",
		"cnae": "4751-2/01", "website": "loja.com.br",
	}, o).Expect(200)
	eq(t, s(t, edited, "cnpj"), cnpj)
	eq(t, s(t, edited, "legalName"), "Loja A Ltda")
	eq(t, s(t, edited, "tradeName"), "Loja Nova")
	eq(t, s(t, edited, "taxRegime"), "lucro_presumido")
	eq(t, s(t, edited, "email"), "contato@loja.com.br")
	eq(t, s(t, edited, "state"), "SP")
	eq(t, s(t, edited, "cnae"), "4751201")
	eq(t, s(t, edited, "website"), "https://loja.com.br")
	eqJSON(t, at(api.get("/v1/companies/current", o).Expect(200), "city"), `"São Paulo"`)
	// The whole registration: what is left out is emptied
	eqJSON(t, at(api.put("/v1/companies/current", M{"legalName": "Loja A Ltda", "tradeName": "Loja Nova"}, o).Expect(200), "city"), `null`)
	for field, body := range map[string]M{
		"legalName": {"legalName": " ", "tradeName": "Loja"},
		"taxRegime": {"legalName": "X", "tradeName": "Y", "taxRegime": "imposto"},
		"email":     {"legalName": "X", "tradeName": "Y", "email": "nope"},
		"state":     {"legalName": "X", "tradeName": "Y", "state": "SPP"},
		"cnae":      {"legalName": "X", "tradeName": "Y", "cnae": "47512"},
		"website":   {"legalName": "X", "tradeName": "Y", "website": "ftp://loja.com.br"},
	} {
		api.put("/v1/companies/current", body, o).Invalid(field)
	}
	// The name in the switcher follows the trade name
	eq(t, s(t, api.get("/v1/auth/me", o).Expect(200), "company.tradeName"), "Loja Nova")
	// Only who has company.update edits; company.read reads
	seller := api.member(o, "seller")
	api.put("/v1/companies/current", M{"legalName": "X", "tradeName": "Y"}, seller).Problem(403, "forbidden")
	manager := api.member(o, "manager")
	eq(t, s(t, api.get("/v1/companies/current", manager).Expect(200), "cnpj"), cnpj)
}
