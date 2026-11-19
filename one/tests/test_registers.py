"""The registers (docs/04 §5, §6) and the seed of a new company (docs/02 §11), from e2e/registers_test.go"""

from accounts.models import Role
from core.models import DocumentSequence
from tests.conftest import all_of, at, find, s, uuid_v7


def test_the_signup_seeds_the_company(api):
    o = api.signup("Loja A")
    units = api.get("/v1/units?sort=code&size=50", o).expect(200)
    assert all_of(units, "code") == ["CX", "G", "HR", "KG", "L", "M", "M2", "ML", "PAR", "PC", "UN"]
    assert at(find(units, "code", "KG"), "decimals") == 3
    stores = api.get("/v1/stores", o).expect(200)
    assert all_of(stores, "name") == ["MATRIZ"]
    assert s(stores, "[0].cnpj") == o.company_id
    warehouses = api.get("/v1/warehouses", o).expect(200)
    assert all_of(warehouses, "code") == ["D01"]
    assert at(warehouses, "[0].isDefault") is True
    assert s(warehouses, "[0].storeId") == s(stores, "[0].id")
    # Each company with its own rows
    assert DocumentSequence.objects.filter(tenant_id=o.company_id).count() == 8
    assert Role.objects.of(o.company_id).filter(is_system=True).count() == 7


def test_units_keep_their_code_in_upper_case(api):
    o = api.signup("Loja A")
    id_ = api.create(o, "/v1/units", {"code": "dz", "description": "Dúzia"})
    unit = api.get("/v1/units/" + id_, o).expect(200)
    assert s(unit, "code") == "DZ"
    assert at(unit, "decimals") == 0
    api.post("/v1/units", {"code": "DZ", "description": "Outra"}, o).expect(409)
    api.post("/v1/units", {"code": "X", "description": "X", "decimals": 5}, o).invalid("decimals")
    api.post("/v1/units", {"code": "X", "description": "X", "decimals": None}, o).problem(400, "bad_request")
    assert all_of(api.get("/v1/units?q=d%C3%BAz", o).expect(200), "code") == ["DZ"]
    assert all_of(api.get("/v1/units?decimals:gte=3&sort=code", o).expect(200), "code") == ["KG", "L"]


def test_a_store_gets_its_default_warehouse(api):
    o = api.signup("Loja A")
    store = api.create(o, "/v1/stores", {"name": "Filial"})
    warehouses = api.get("/v1/warehouses?storeId=" + store, o).expect(200)
    assert all_of(warehouses, "code") == ["D02"]
    assert s(warehouses, "[0].name") == "Principal"
    assert at(warehouses, "[0].isDefault") is True
    # The warehouses go with the store
    api.delete("/v1/stores/" + store, o).expect(204)
    assert api.get("/v1/warehouses?storeId=" + store, o).expect(200) == []


def test_a_store_has_one_default_warehouse(api):
    o = api.signup("Loja A")
    store = api.store(o)
    first = s(api.get("/v1/warehouses?isDefault=true", o).expect(200), "[0].id")
    api.post("/v1/warehouses", {"storeId": uuid_v7(), "code": "x", "name": "X"}, o).invalid("storeId")
    api.post("/v1/warehouses", {"code": "x", "name": "X"}, o).invalid("storeId")
    second = api.create(o, "/v1/warehouses", {"storeId": store, "code": "loja", "name": "Loja"})
    created = api.get("/v1/warehouses/" + second, o).expect(200)
    assert s(created, "code") == "LOJA"
    assert at(created, "isDefault") is False
    assert at(created, "allowSale") is True
    # The code is unique in the company
    api.post("/v1/warehouses", {"storeId": store, "code": "LOJA", "name": "Outra"}, o).expect(409)
    # A new default takes the place of the old one
    api.put(
        "/v1/warehouses/" + second, {"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": True}, o
    ).expect(204)
    assert all_of(api.get("/v1/warehouses?isDefault=true", o).expect(200), "id") == [second]
    assert at(api.get("/v1/warehouses/" + first, o).expect(200), "isDefault") is False
    # The default cannot be unset nor deleted
    api.put(
        "/v1/warehouses/" + second, {"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": False}, o
    ).invalid("isDefault")
    api.delete("/v1/warehouses/" + second, o).problem(409, "default_warehouse")
    api.delete("/v1/warehouses/" + first, o).expect(204)
