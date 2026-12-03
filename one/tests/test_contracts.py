"""The contracts of the sale and of the service order (docs/04 §8.1), from e2e/contracts_test.go"""

from tests.conftest import all_of, at, s
from tests.test_sales import sale_body, stocked
from tests.test_services import service_order

CT = "/v1/contract-templates"


def test_the_company_personalizes_its_contracts(api):
    o = api.signup("Loja A")
    # The texts of the platform and the fields of each kind
    defaults = api.get(CT + "/defaults", o).expect(200)
    assert all_of(defaults, "kind") == ["sale", "service_order"]
    assert s(defaults, "[1].name") == "Contrato de prestação de serviços"
    keys = all_of(at(defaults, "[1].fields"), "key")
    assert "cliente.nome" in keys and "os.equipamentos" in keys
    assert not any(key.startswith("venda.") for key in keys)
    assert "{{cliente.nome}}" in s(defaults, "[1].body")
    # One of each kind; the fields of the text are those of its kind
    api.post(CT, {"kind": "rent", "name": "X", "body": "Y"}, o).invalid("kind")
    api.post(CT, {"kind": "sale", "name": " ", "body": "Y"}, o).invalid("name")
    api.post(CT, {"kind": "sale", "name": "X", "body": "De {{cliente.nome}} na {{os.numero}}"}, o).invalid("body")
    body = {"kind": "service_order", "name": " Contrato da loja ", "body": "Cliente {{ cliente.nome }}"}
    id_ = api.create(o, CT, body)
    assert s(api.get(f"{CT}/{id_}", o).expect(200), "name") == "Contrato da loja"
    api.post(CT, {"kind": "service_order", "name": "Outro", "body": "Y"}, o).expect(409)
    api.put(f"{CT}/{id_}", {"kind": "sale", "name": "X", "body": "Y"}, o).invalid("kind")
    body = {"kind": "service_order", "name": "Contrato da loja", "body": "Cliente {{cliente.nome}}, OS {{os.numero}}"}
    api.put(f"{CT}/{id_}", body, o).expect(204)
    # Only who may sees and changes them: the admin and the manager, not the seller
    seller = api.member(o, "seller")
    api.get(CT, seller).expect(403)
    api.get(CT + "/defaults", seller).expect(403)
    manager = api.member(o, "manager")
    assert len(api.get(CT, manager).expect(200)) == 1
    # Each company has its own
    b = api.signup("Loja B")
    assert len(api.get(CT, b).expect(200)) == 0
    api.get(f"{CT}/{id_}", b).expect(404)
    # Excluded, the default is back (and it is in the trash)
    api.delete(f"{CT}/{id_}", o).expect(204)
    assert len(api.get(CT + "/trash", o).expect(200)) == 1


def test_the_order_prints_the_contract_filled(api):
    o = api.signup("Loja A")
    partner = {
        "personType": "individual",
        "name": "Carlos Souza",
        "document": "12345678909",
        "mobile": "11987654321",
        "addresses": [
            {
                "street": "Rua A",
                "number": "10",
                "district": "Centro",
                "city": "Campinas",
                "state": "SP",
                "isDefault": True,
            }
        ],
    }
    c = api.create(o, "/v1/partners", partner)
    order = api.create(o, "/v1/service-orders", service_order(api, o, c, []))
    # The default, filled with the customer, the company and the order
    printed = api.get(f"/v1/service-orders/{order}/print", o).expect(200)
    assert s(printed, "contract.kind") == "service_order"
    assert s(printed, "contract.name") == "Contrato de prestação de serviços"
    body = s(printed, "contract.body")
    for want in [
        "**Carlos Souza**",
        "CPF 123.456.789-09",
        "Rua A, 10 — Centro — Campinas/SP",
        "(11) 98765-4321",
        s(printed, "order.code"),
        "Celular X10 (série SN-123)",
        "Não liga",
        "90 dias",
    ]:
        assert want in body, want
    assert "{{" not in body
    assert s(printed, "customer.address") == "Rua A, 10 — Centro — Campinas/SP"
    # The company's own, as it is now; a field without a value is a line to fill by hand
    own = "Eu, {{cliente.nome}} ({{cliente.email}}), deixo {{os.equipamentos}} na {{loja.nome}}."
    api.create(o, CT, {"kind": "service_order", "name": "Termo de entrada", "body": own})
    printed = api.get(f"/v1/service-orders/{order}/print", o).expect(200)
    assert s(printed, "contract.name") == "Termo de entrada"
    store = s(api.get("/v1/stores/" + api.store(o), o).expect(200), "name")
    assert (
        s(printed, "contract.body")
        == f"Eu, Carlos Souza (________________), deixo Celular X10 (série SN-123) na {store}."
    )
    # Who prints the order prints its contract, without the permission of the templates
    seller = api.member(o, "seller")
    mine = api.create(seller, "/v1/service-orders", service_order(api, seller, c, []))
    assert s(api.get(f"/v1/service-orders/{mine}/print", seller).expect(200), "contract.name") == "Termo de entrada"


def test_the_sale_prints_the_contract_filled(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "90.25")
    id_ = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "2", "unitPrice": "90"}]))
    printed = api.get(f"/v1/sales-orders/{id_}/print", o).expect(200)
    assert s(printed, "contract.kind") == "sale"
    assert s(printed, "contract.name") == "Contrato de compra e venda"
    body = s(printed, "contract.body")
    for want in [
        "**Consumidor final**",
        s(printed, "order.code"),
        "2 UN Produto A",
        "R$ 180,00",
        "cento e oitenta reais",
    ]:
        assert want in body, want
    assert "{{" not in body
