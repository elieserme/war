package e2e_test

// The contracts of the sale and of the service order (04 §8.1)

import (
	"strings"
	"testing"
)

func TestTheCompanyPersonalizesItsContracts(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	// The texts of the platform and the fields of each kind
	defaults := api.get("/v1/contract-templates/defaults", o).Expect(200)
	eqList(t, all(t, defaults, "kind"), "sale", "service_order")
	eq(t, s(t, defaults, "[1].name"), "Contrato de prestação de serviços")
	keys := strings.Join(all(t, at(defaults, "[1].fields"), "key"), " ")
	truth(t, strings.Contains(keys, "cliente.nome") && strings.Contains(keys, "os.equipamentos") && !strings.Contains(keys, "venda."), keys)
	truth(t, strings.Contains(s(t, defaults, "[1].body"), "{{cliente.nome}}"), "the default takes the fields")
	// One of each kind; the fields of the text are those of its kind
	api.post("/v1/contract-templates", M{"kind": "rent", "name": "X", "body": "Y"}, o).Invalid("kind")
	api.post("/v1/contract-templates", M{"kind": "sale", "name": " ", "body": "Y"}, o).Invalid("name")
	api.post("/v1/contract-templates", M{"kind": "sale", "name": "X", "body": "De {{cliente.nome}} na {{os.numero}}"}, o).Invalid("body")
	id := api.create(o, "/v1/contract-templates", M{"kind": "service_order", "name": " Contrato da loja ", "body": "Cliente {{ cliente.nome }}"})
	eq(t, s(t, api.get("/v1/contract-templates/"+id, o).Expect(200), "name"), "Contrato da loja")
	api.post("/v1/contract-templates", M{"kind": "service_order", "name": "Outro", "body": "Y"}, o).Expect(409)
	api.put("/v1/contract-templates/"+id, M{"kind": "sale", "name": "X", "body": "Y"}, o).Invalid("kind")
	api.put("/v1/contract-templates/"+id, M{"kind": "service_order", "name": "Contrato da loja", "body": "Cliente {{cliente.nome}}, OS {{os.numero}}"}, o).Expect(204)
	// Only who may sees and changes them: the admin and the manager, not the seller
	seller := api.member(o, "seller")
	api.get("/v1/contract-templates", seller).Expect(403)
	api.get("/v1/contract-templates/defaults", seller).Expect(403)
	manager := api.member(o, "manager")
	eq(t, size(t, api.get("/v1/contract-templates", manager).Expect(200)), 1)
	// Each company has its own
	b := api.signup("Loja B")
	eq(t, size(t, api.get("/v1/contract-templates", b).Expect(200)), 0)
	api.get("/v1/contract-templates/"+id, b).Expect(404)
	// Excluded, the default is back (and it is in the trash)
	api.delete("/v1/contract-templates/"+id, o).Expect(204)
	eq(t, size(t, api.get("/v1/contract-templates/trash", o).Expect(200)), 1)
}

func TestTheOrderPrintsTheContractFilled(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	c := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Carlos Souza", "document": "12345678909", "mobile": "11987654321",
		"addresses": A{M{"street": "Rua A", "number": "10", "district": "Centro", "city": "Campinas", "state": "SP", "isDefault": true}}})
	order := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{}))
	// The default, filled with the customer, the company and the order
	print := api.get("/v1/service-orders/"+order+"/print", o).Expect(200)
	eq(t, s(t, print, "contract.kind"), "service_order")
	eq(t, s(t, print, "contract.name"), "Contrato de prestação de serviços")
	body := s(t, print, "contract.body")
	for _, want := range []string{"**Carlos Souza**", "CPF 123.456.789-09", "Rua A, 10 — Centro — Campinas/SP", "(11) 98765-4321",
		s(t, print, "order.code"), "Celular X10 (série SN-123)", "Não liga", "90 dias"} {
		truth(t, strings.Contains(body, want), want, body)
	}
	truth(t, !strings.Contains(body, "{{"), "every field filled", body)
	eq(t, s(t, print, "customer.address"), "Rua A, 10 — Centro — Campinas/SP")
	// The company's own, as it is now; a field without a value is a line to fill by hand
	api.create(o, "/v1/contract-templates", M{"kind": "service_order", "name": "Termo de entrada",
		"body": "Eu, {{cliente.nome}} ({{cliente.email}}), deixo {{os.equipamentos}} na {{loja.nome}}."})
	print = api.get("/v1/service-orders/"+order+"/print", o).Expect(200)
	eq(t, s(t, print, "contract.name"), "Termo de entrada")
	eq(t, s(t, print, "contract.body"), "Eu, Carlos Souza (________________), deixo Celular X10 (série SN-123) na "+
		s(t, api.get("/v1/stores/"+api.store(o), o).Expect(200), "name")+".")
	// Who prints the order prints its contract, without the permission of the templates
	seller := api.member(o, "seller")
	mine := api.create(seller, "/v1/service-orders", serviceOrder(api, seller, c, A{}))
	eq(t, s(t, api.get("/v1/service-orders/"+mine+"/print", seller).Expect(200), "contract.name"), "Termo de entrada")
}

func TestTheSalePrintsTheContractFilled(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "90.25")
	id := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "2", "unitPrice": "90"}}))
	print := api.get("/v1/sales-orders/"+id+"/print", o).Expect(200)
	eq(t, s(t, print, "contract.kind"), "sale")
	eq(t, s(t, print, "contract.name"), "Contrato de compra e venda")
	body := s(t, print, "contract.body")
	for _, want := range []string{"**Consumidor final**", s(t, print, "order.code"), "2 UN Produto A", "R$ 180,00",
		"cento e oitenta reais", "Loja A"} {
		truth(t, strings.Contains(body, want), want, body)
	}
	truth(t, !strings.Contains(body, "{{"), "every field filled", body)
}
