"""Partners, payment methods and terms (docs/04 §5, §8), from e2e/partners_test.go"""

from urllib.parse import quote

from tests.conftest import all_of, at, find, numeric_cnpj, s, uuid_v7


def test_a_partner_keeps_its_addresses_and_contacts(api):
    o = api.signup("Loja A")
    c = numeric_cnpj()
    body = {
        "personType": "company",
        "document": c,
        "name": "Fornecedor Ltda",
        "isSupplier": True,
        "email": "Compras@Fornecedor.com.br",
        "tags": ["atacado"],
        "addresses": [
            {"street": "Rua B", "city": "Campinas", "state": "SP"},
            {"street": "Rua A", "city": "São Paulo", "state": "sp", "zipCode": "01310-100", "isDefault": True},
        ],
        "contacts": [{"name": "João"}, {"name": "Ana"}],
    }
    id_ = api.create(o, "/v1/partners", body)
    partner = api.get("/v1/partners/" + id_, o).expect(200)
    assert s(partner, "document") == c
    assert s(partner, "email") == "compras@fornecedor.com.br"
    assert at(partner, "tags") == ["atacado"]
    assert at(partner, "isCustomer") is True
    assert s(partner, "ieIndicator") == "non_contributor"
    # The default address first
    assert s(partner, "addresses[0].state") == "SP"
    assert s(partner, "addresses[0].zipCode") == "01310100"
    assert s(partner, "addresses[0].kind") == "main"
    assert s(partner, "addresses[1].street") == "Rua B"
    assert sorted(all_of(at(partner, "contacts"), "name")) == ["Ana", "João"]
    # Items without id are created, missing ones are deleted
    joao = find(at(partner, "contacts"), "name", "João")
    body["addresses"] = at(partner, "addresses")
    body["contacts"] = [joao, {"name": "Carla"}]
    api.put("/v1/partners/" + id_, body, o).expect(204)
    partner = api.get("/v1/partners/" + id_, o).expect(200)
    assert sorted(all_of(at(partner, "contacts"), "name")) == ["Carla", "João"]
    assert s(find(at(partner, "contacts"), "name", "João"), "id") == s(joao, "id")
    formatted = f"{c[:2]}.{c[2:5]}.{c[5:8]}/{c[8:12]}-{c[12:]}"
    assert s(api.get("/v1/partners/lookup?document=" + quote(formatted, safe=""), o).expect(200), "id") == id_
    api.get("/v1/partners/lookup?document=11444777000161", o).expect(404)
    api.get("/v1/partners/lookup", o).invalid("document")
    assert all_of(api.get("/v1/partners?q=FORNEC", o).expect(200), "id") == [id_]
    assert all_of(api.get("/v1/partners?isSupplier=true", o).expect(200), "id") == [id_]
    assert api.get("/v1/partners?isSupplier=false", o).expect(200) == []
    api.get("/v1/partners?isSupplier=talvez", o).expect(400)
    # The document is unique in the company
    api.post("/v1/partners", body, o).expect(409)
    assert all_of(api.get(f"/v1/partners/{id_}/revisions", o).expect(200), "type") == ["create", "update"]


def test_partners_are_validated(api):
    o = api.signup("Loja A")
    p = "/v1/partners"
    api.post(p, {"personType": "individual", "name": "Maria", "document": "12345678900"}, o).invalid("document")
    api.post(p, {"personType": "company", "name": "Empresa", "document": "11111111111111"}, o).invalid("document")
    api.post(p, {"personType": "individual", "name": "Maria", "isCustomer": False}, o).invalid("isCustomer")
    api.post(p, {"personType": "pessoa", "name": "Maria"}, o).invalid("personType")
    body = api.post(
        p,
        {"personType": "individual", "name": "Maria", "addresses": [{"street": "Rua", "city": "X", "state": "XX"}]},
        o,
    ).expect(422)
    assert at(body, "errors")["addresses[0].state"] == ["UF inválida."]
    two_defaults = [
        {"street": "Rua", "city": "X", "state": "SP", "isDefault": True},
        {"street": "Rua", "city": "Y", "state": "SP", "isDefault": True},
    ]
    api.post(p, {"personType": "individual", "name": "Maria", "addresses": two_defaults}, o).invalid("addresses")
    api.post(p, {"personType": "individual", "name": "Maria", "defaultPaymentTermId": uuid_v7()}, o).invalid(
        "defaultPaymentTermId"
    )
    api.post(p, {"personType": "individual", "name": "Maria", "birthDate": "2999-01-01"}, o).invalid("birthDate")
    created = api.post(p, {"personType": "individual", "name": "Maria", "document": "529.982.247-25"}, o)
    assert s(created.expect(201), "document") == "52998224725"


def test_the_signup_seeds_the_payment_methods_and_terms(api):
    o = api.signup("Loja A")
    methods = api.get("/v1/payment-methods?sort=sortOrder", o).expect(200)
    assert all_of(methods, "name") == [
        "Dinheiro",
        "PIX",
        "Cartão de débito",
        "Cartão de crédito",
        "Boleto",
        "Transferência",
        "Crediário",
    ]
    cash = find(methods, "kind", "cash")
    assert at(cash, "allowsChange") is True
    assert isinstance(at(cash, "financialAccountId"), str)
    assert s(cash, "feePercent") == "0.0000"
    terms = api.get("/v1/payment-terms", o).expect(200)
    assert sorted(all_of(terms, "name")) == ["30 dias", "30/60", "30/60/90", "À vista"]
    assert at(find(terms, "name", "30/60/90"), "installments") == [
        {"days": 30, "percent": "33.3334"},
        {"days": 60, "percent": "33.3333"},
        {"days": 90, "percent": "33.3333"},
    ]
    accounts = api.get("/v1/financial-accounts", o).expect(200)
    assert s(find(accounts, "id", at(cash, "financialAccountId")), "name") == "Caixa da loja"
    assert len(api.get("/v1/financial-categories?size=50", o).expect(200)) == 19


def test_payment_terms_add_to_a_hundred_percent(api):
    o = api.signup("Loja A")
    p = "/v1/payment-terms"
    id_ = api.create(
        o, p, {"name": "15/30", "installments": [{"days": 15, "percent": "50"}, {"days": 30, "percent": 50}]}
    )
    term = api.get(f"{p}/{id_}", o).expect(200)
    assert at(term, "installments") == [{"days": 15, "percent": "50"}, {"days": 30, "percent": "50"}]
    body = api.post(
        p, {"name": "X", "installments": [{"days": 15, "percent": "50"}, {"days": 30, "percent": "40"}]}, o
    ).problem(422, "validation_error")
    assert at(body, "errors")["installments"][0] == "A soma dos percentuais deve ser 100 (hoje 90)."
    api.post(
        p, {"name": "X", "installments": [{"days": 30, "percent": "50"}, {"days": 15, "percent": "50"}]}, o
    ).invalid("installments[1].days")
    api.post(p, {"name": "X", "installments": []}, o).invalid("installments")
    api.post(p, {"name": "X", "installments": [{"days": 30, "percent": "0"}]}, o).invalid("installments[0].percent")
    api.post(p, {"name": "X", "installments": [{"percent": "100"}]}, o).invalid("installments[0].days")
    # A term in use by a partner stays
    api.create(o, "/v1/partners", {"personType": "individual", "name": "Maria", "defaultPaymentTermId": id_})
    api.delete(f"{p}/{id_}", o).expect(409)


def test_payment_methods_point_to_an_account(api):
    o = api.signup("Loja A")
    p = "/v1/payment-methods"
    api.post(p, {"name": "Vale", "kind": "voucher", "financialAccountId": uuid_v7()}, o).invalid("financialAccountId")
    api.post(p, {"name": "Vale", "kind": "cheque"}, o).invalid("kind")
    api.post(p, {"name": "Vale", "kind": "voucher", "feePercent": "101"}, o).invalid("feePercent")
    account = s(api.get(p + "?kind=cash", o).expect(200), "[0].financialAccountId")
    id_ = api.create(o, p, {"name": "Vale", "kind": "voucher", "financialAccountId": account})
    method = api.get(f"{p}/{id_}", o).expect(200)
    assert at(method, "maxInstallments") == 1
    assert at(method, "availableInPos") is True


def test_the_catalog_needs_its_permissions(api):
    owner = api.signup("Loja A")
    sl = api.member(owner, "seller")
    api.get("/v1/products", sl).expect(200)
    api.get("/v1/product-categories/tree", sl).expect(200)
    api.post("/v1/products/bulk-price", {"productIds": [uuid_v7()], "mode": "fixed", "value": "1"}, sl).problem(
        403, "forbidden"
    )
    api.post("/v1/payment-terms", {"name": "X", "installments": [{"days": 0, "percent": "100"}]}, sl).expect(403)


def test_the_search_ignores_accents_and_case(api):
    o = api.signup("Loja A")

    def partner(name):
        return {"personType": "individual", "name": name, "isCustomer": True}

    joao = api.create(o, "/v1/partners", partner("João Árvore"))
    aurea = api.create(o, "/v1/partners", partner("ÁUREA SOUZA"))
    percent = api.create(o, "/v1/partners", partner("Desconto 100% Silva"))

    def search(q):
        return all_of(api.get(f"/v1/partners?q={quote(q, safe='')}&sort=name", o).expect(200), "id")

    # Either side may have the accents or the capitals
    assert search("joao") == [joao]
    assert search("ARVORE") == [joao]
    assert search("Jôão") == [joao]
    assert search("áurea") == [aurea]
    assert search("aurea souza") == [aurea]
    # The wildcards of LIKE are text
    assert search("100%") == [percent]
    assert search("%") == [percent]
    assert search("_") == []
    # The searches of the other lists go through the same comparison
    unit = api.unit_id(o, "UN")
    api.create(o, "/v1/products", {"sku": "CAFE-1", "name": "Café Torrado", "unitId": unit, "salePrice": "10.00"})
    assert all_of(api.get("/v1/products?q=cafe", o).expect(200), "name") == ["Café Torrado"]
