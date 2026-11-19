"""The company of the token and the isolation of the companies (company_test.go, tenancy_test.go)"""

import pytest

from tests.conftest import all_of, at, email, s


def test_the_company_is_read_and_edited_without_its_cnpj(api):
    o = api.signup("Loja A")
    company = api.get("/v1/companies/current", o).expect(200)
    cnpj = s(company, "cnpj")
    assert s(company, "tradeName") == "Loja A"
    edited = api.put(
        "/v1/companies/current",
        {
            "cnpj": "11222333000181",
            "legalName": " Loja A Ltda ",
            "tradeName": "Loja Nova",
            "taxRegime": "lucro_presumido",
            "email": " CONTATO@LOJA.COM.BR ",
            "phone": "11999990000",
            "zipCode": "01001000",
            "street": "Praça da Sé",
            "number": "1",
            "district": "Sé",
            "city": "São Paulo",
            "cityIbgeCode": "3550308",
            "state": "sp",
        },
        o,
    ).expect(200)
    assert s(edited, "cnpj") == cnpj
    assert s(edited, "legalName") == "Loja A Ltda"
    assert s(edited, "tradeName") == "Loja Nova"
    assert s(edited, "taxRegime") == "lucro_presumido"
    assert s(edited, "email") == "contato@loja.com.br"
    assert s(edited, "state") == "SP"
    assert at(api.get("/v1/companies/current", o).expect(200), "city") == "São Paulo"
    # The whole registration: what is left out is emptied
    cleared = api.put("/v1/companies/current", {"legalName": "Loja A Ltda", "tradeName": "Loja Nova"}, o).expect(200)
    assert at(cleared, "city") is None
    for field, body in {
        "legalName": {"legalName": " ", "tradeName": "Loja"},
        "taxRegime": {"legalName": "X", "tradeName": "Y", "taxRegime": "imposto"},
        "email": {"legalName": "X", "tradeName": "Y", "email": "nope"},
        "state": {"legalName": "X", "tradeName": "Y", "state": "SPP"},
    }.items():
        api.put("/v1/companies/current", body, o).invalid(field)
    # The name in the switcher follows the trade name
    assert s(api.get("/v1/auth/me", o).expect(200), "company.tradeName") == "Loja Nova"
    # Only who has company.update edits; company.read reads
    seller = api.member(o, "seller")
    api.put("/v1/companies/current", {"legalName": "X", "tradeName": "Y"}, seller).problem(403, "forbidden")
    manager = api.member(o, "manager")
    assert s(api.get("/v1/companies/current", manager).expect(200), "cnpj") == cnpj


def test_a_reference_to_another_company_is_not_found(api):
    a, b = api.signup("Loja A"), api.signup("Loja B")
    store_a = api.store(a)
    api.post("/v1/warehouses", {"storeId": store_a, "code": "X1", "name": "X"}, b).invalid("storeId")


def test_a_company_never_sees_the_rows_of_another(api):
    a, b = api.signup("Loja A"), api.signup("Loja B")
    id_ = api.create(a, "/v1/colors", {"name": "Azul exclusivo", "rgb": "#0000ff"})
    assert api.get("/v1/colors", b).expect(200) == []
    assert api.get("/v1/colors/count", b).text() == "0"
    api.get("/v1/colors/" + id_, b).problem(404, "not_found")
    api.delete("/v1/colors/" + id_, b).problem(404, "not_found")
    api.get(f"/v1/colors/{id_}/revisions", b).problem(404, "not_found")
    api.send("POST", f"/v1/colors/{id_}/restore", raw="null", token=b.access).problem(404, "not_found")
    # The uniques are per company, so the same name is no conflict
    api.post("/v1/colors", {"name": "Azul exclusivo"}, b).expect(201)
    # The ids are global here (one UUIDv7 key): the PUT of B on an id of A is a conflict, and
    # the record of A stays (an accepted deviation from the Go API, which answers 201)
    api.put("/v1/colors/" + id_, {"name": "Roubado", "rgb": "#000000"}, b).expect(409)
    assert s(api.get("/v1/colors/" + id_, a).expect(200), "name") == "AZUL EXCLUSIVO"
    # The seed of each company is its own: the same codes, other ids
    roles_a = all_of(api.get("/v1/roles", a).expect(200), "id")
    roles_b = all_of(api.get("/v1/roles", b).expect(200), "id")
    assert len(roles_a) == 7
    assert not set(roles_a) & set(roles_b)
    # The members and invitations too
    api.invite(a, email("x"), "seller")
    assert api.get("/v1/users/invitations", b).expect(200) == []
    assert len(api.get("/v1/users", b).expect(200)) == 1
    member_a = api.member_id(a, a.email)
    api.get("/v1/users/" + member_a, b).problem(404, "not_found")


@pytest.mark.django_db
def test_the_company_tables_need_a_company():
    """A query of a company table names the tenant: TenantQuerySet.of refuses none"""
    from registers.models import Color

    with pytest.raises(RuntimeError):
        list(Color.objects.of(None))
