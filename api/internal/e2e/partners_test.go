package e2e_test

// Partners, payment methods and terms (04 §5, §8)

import (
	"fmt"
	"net/url"
	"sort"
	"testing"
)

func TestAPartnerKeepsItsAddressesAndContacts(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	c := numericCNPJ()
	body := M{
		"personType": "company", "document": c, "name": "Fornecedor Ltda", "isSupplier": true,
		"email": "Compras@Fornecedor.com.br", "tags": A{"atacado"},
		"addresses": A{
			M{"street": "Rua B", "city": "Campinas", "state": "SP"},
			M{"street": "Rua A", "city": "São Paulo", "state": "sp", "zipCode": "01310-100", "isDefault": true},
		},
		"contacts": A{M{"name": "João"}, M{"name": "Ana"}},
	}
	id := api.create(o, "/v1/partners", body)
	partner := api.get("/v1/partners/"+id, o).Expect(200)
	eq(t, s(t, partner, "document"), c)
	eq(t, s(t, partner, "email"), "compras@fornecedor.com.br")
	eqJSON(t, at(partner, "tags"), `["atacado"]`)
	eqJSON(t, at(partner, "isCustomer"), `true`)
	eq(t, s(t, partner, "ieIndicator"), "non_contributor")
	// The default address first
	eq(t, s(t, partner, "addresses[0].state"), "SP")
	eq(t, s(t, partner, "addresses[0].zipCode"), "01310100")
	eq(t, s(t, partner, "addresses[0].kind"), "main")
	eq(t, s(t, partner, "addresses[1].street"), "Rua B")
	contacts := all(t, at(partner, "contacts"), "name")
	sort.Strings(contacts)
	eqList(t, contacts, "Ana", "João")
	// Items without id are created, missing ones are deleted
	joao := find(t, at(partner, "contacts"), "name", "João")
	body["addresses"] = at(partner, "addresses")
	body["contacts"] = A{joao, M{"name": "Carla"}}
	api.put("/v1/partners/"+id, body, o).Expect(204)
	partner = api.get("/v1/partners/"+id, o).Expect(200)
	contacts = all(t, at(partner, "contacts"), "name")
	sort.Strings(contacts)
	eqList(t, contacts, "Carla", "João")
	eq(t, s(t, find(t, at(partner, "contacts"), "name", "João"), "id"), s(t, joao, "id"))
	formatted := fmt.Sprintf("%s.%s.%s/%s-%s", c[:2], c[2:5], c[5:8], c[8:12], c[12:])
	eq(t, s(t, api.get("/v1/partners/lookup?document="+url.QueryEscape(formatted), o).Expect(200), "id"), id)
	api.get("/v1/partners/lookup?document=11444777000161", o).Expect(404)
	api.get("/v1/partners/lookup", o).Invalid("document")
	eqList(t, all(t, api.get("/v1/partners?q=FORNEC", o).Expect(200), "id"), id)
	eqList(t, all(t, api.get("/v1/partners?isSupplier=true", o).Expect(200), "id"), id)
	eqJSON(t, api.get("/v1/partners?isSupplier=false", o).Expect(200), `[]`)
	api.get("/v1/partners?isSupplier=talvez", o).Expect(400)
	// The document is unique in the company
	api.post("/v1/partners", body, o).Expect(409)
	eqList(t, all(t, api.get("/v1/partners/"+id+"/revisions", o).Expect(200), "type"), "create", "update")
}

func TestPartnersAreValidated(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "document": "12345678900"}, o).Invalid("document")
	api.post("/v1/partners", M{"personType": "company", "name": "Empresa", "document": "11111111111111"}, o).Invalid("document")
	api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "isCustomer": false}, o).Invalid("isCustomer")
	api.post("/v1/partners", M{"personType": "pessoa", "name": "Maria"}, o).Invalid("personType")
	body := api.post("/v1/partners", M{"personType": "individual", "name": "Maria",
		"addresses": A{M{"street": "Rua", "city": "X", "state": "XX"}}}, o).Expect(422)
	eqJSON(t, at(body, "errors").(map[string]any)["addresses[0].state"], `["UF inválida."]`)
	api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "addresses": A{
		M{"street": "Rua", "city": "X", "state": "SP", "isDefault": true},
		M{"street": "Rua", "city": "Y", "state": "SP", "isDefault": true},
	}}, o).Invalid("addresses")
	api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "defaultPaymentTermId": uuidV7()}, o).Invalid("defaultPaymentTermId")
	api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "birthDate": "2999-01-01"}, o).Invalid("birthDate")
	created := api.post("/v1/partners", M{"personType": "individual", "name": "Maria", "document": "529.982.247-25"}, o)
	eq(t, s(t, created.Expect(201), "document"), "52998224725")
}

func TestTheSignupSeedsThePaymentMethodsAndTerms(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	methods := api.get("/v1/payment-methods?sort=sortOrder", o).Expect(200)
	eqList(t, all(t, methods, "name"), "Dinheiro", "PIX", "Cartão de débito", "Cartão de crédito", "Boleto", "Transferência", "Crediário")
	cash := find(t, methods, "kind", "cash")
	eqJSON(t, at(cash, "allowsChange"), `true`)
	_, ok := at(cash, "financialAccountId").(string)
	truth(t, ok, "financialAccountId")
	eq(t, s(t, cash, "feePercent"), "0.0000")
	terms := all(t, api.get("/v1/payment-terms", o).Expect(200), "name")
	sort.Strings(terms)
	eqList(t, terms, "30 dias", "30/60", "30/60/90", "À vista")
	three := find(t, api.get("/v1/payment-terms", o).Expect(200), "name", "30/60/90")
	eqJSON(t, at(three, "installments"), `[{"days": 30, "percent": "33.3334"}, {"days": 60, "percent": "33.3333"}, {"days": 90, "percent": "33.3333"}]`)
}

func TestPaymentTermsAddToAHundredPercent(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/payment-terms", M{"name": "15/30", "installments": A{M{"days": 15, "percent": "50"}, M{"days": 30, "percent": 50}}})
	term := api.get("/v1/payment-terms/"+id, o).Expect(200)
	eqJSON(t, at(term, "installments"), `[{"days": 15, "percent": "50"}, {"days": 30, "percent": "50"}]`)
	body := api.post("/v1/payment-terms", M{"name": "X", "installments": A{M{"days": 15, "percent": "50"}, M{"days": 30, "percent": "40"}}}, o).
		Problem(422, "validation_error")
	eq(t, s(t, at(body, "errors").(map[string]any)["installments"], "[0]"), "A soma dos percentuais deve ser 100 (hoje 90).")
	api.post("/v1/payment-terms", M{"name": "X", "installments": A{M{"days": 30, "percent": "50"}, M{"days": 15, "percent": "50"}}}, o).Invalid("installments[1].days")
	api.post("/v1/payment-terms", M{"name": "X", "installments": A{}}, o).Invalid("installments")
	api.post("/v1/payment-terms", M{"name": "X", "installments": A{M{"days": 30, "percent": "0"}}}, o).Invalid("installments[0].percent")
	api.post("/v1/payment-terms", M{"name": "X", "installments": A{M{"percent": "100"}}}, o).Invalid("installments[0].days")
	// A term in use by a partner stays
	api.create(o, "/v1/partners", M{"personType": "individual", "name": "Maria", "defaultPaymentTermId": id})
	api.delete("/v1/payment-terms/"+id, o).Expect(409)
}

func TestPaymentMethodsPointToAnAccount(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	api.post("/v1/payment-methods", M{"name": "Vale", "kind": "voucher", "financialAccountId": uuidV7()}, o).Invalid("financialAccountId")
	api.post("/v1/payment-methods", M{"name": "Vale", "kind": "cheque"}, o).Invalid("kind")
	api.post("/v1/payment-methods", M{"name": "Vale", "kind": "voucher", "feePercent": "101"}, o).Invalid("feePercent")
	account := s(t, api.get("/v1/payment-methods?kind=cash", o).Expect(200), "[0].financialAccountId")
	id := api.create(o, "/v1/payment-methods", M{"name": "Vale", "kind": "voucher", "financialAccountId": account})
	method := api.get("/v1/payment-methods/"+id, o).Expect(200)
	eqJSON(t, at(method, "maxInstallments"), `1`)
	eqJSON(t, at(method, "availableInPos"), `true`)
}

func TestTheCatalogNeedsItsPermissions(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	sl := api.member(owner, "seller")
	api.get("/v1/products", sl).Expect(200)
	api.get("/v1/product-categories/tree", sl).Expect(200)
	api.post("/v1/products/bulk-price", M{"productIds": A{uuidV7()}, "mode": "fixed", "value": "1"}, sl).Problem(403, "forbidden")
	api.post("/v1/payment-terms", M{"name": "X", "installments": A{M{"days": 0, "percent": "100"}}}, sl).Expect(403)
}

func TestTheSearchIgnoresAccentsAndCase(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	partner := func(name string) M { return M{"personType": "individual", "name": name, "isCustomer": true} }
	joao := api.create(o, "/v1/partners", partner("João Árvore"))
	aurea := api.create(o, "/v1/partners", partner("ÁUREA SOUZA"))
	percent := api.create(o, "/v1/partners", partner("Desconto 100% Silva"))
	search := func(q string) []string {
		return all(t, api.get("/v1/partners?q="+url.QueryEscape(q)+"&sort=name", o).Expect(200), "id")
	}
	// Either side may have the accents or the capitals
	eqList(t, search("joao"), joao)
	eqList(t, search("ARVORE"), joao)
	eqList(t, search("Jôão"), joao)
	eqList(t, search("áurea"), aurea)
	eqList(t, search("aurea souza"), aurea)
	// The wildcards of LIKE are text
	eqList(t, search("100%"), percent)
	eqList(t, search("%"), percent)
	eqList(t, search("_"))
	// The searches of the other lists go through the same comparison
	api.create(o, "/v1/products", M{"sku": "CAFE-1", "name": "Café Torrado", "unitId": api.unitID(o, "UN"), "salePrice": "10.00"})
	eqList(t, all(t, api.get("/v1/products?q=cafe", o).Expect(200), "name"), "Café Torrado")
	for _, n := range all(t, api.get("/v1/stock/balances?q=CAF%C3%89", o).Expect(200), "name") {
		eq(t, n, "Café Torrado")
	}
}
