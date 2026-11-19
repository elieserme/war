"""The CRUD of the resources on colors, brands and stores (docs/02 §8.1), from e2e/catalog_test.go"""

from tests.conftest import all_of, at, numeric_cnpj, s, uuid_v7


def test_crud_of_a_color(api):
    o = api.signup("Loja A")
    reply = api.post("/v1/colors", {"name": "red", "rgb": "#f00"}, o)
    created = reply.expect(201)
    assert "/v1/colors/" in reply.headers.get("Location")
    id_ = reply.location_id()
    assert s(created, "id") == id_
    # The audit columns are filters and sorts, not part of the answer
    assert "createdAt" not in created
    assert s(api.get("/v1/colors/" + id_, o).expect(200), "name") == "RED"
    api.put("/v1/colors/" + id_, {"name": "dark red", "rgb": "#800"}, o).expect(204)
    assert s(api.get("/v1/colors/" + id_, o).expect(200), "name") == "DARK RED"
    api.delete("/v1/colors/" + id_, o).expect(204)
    api.get("/v1/colors/" + id_, o).expect(404)


def test_put_creates_when_the_id_is_new(api):
    o = api.signup("Loja A")
    id_ = uuid_v7()
    reply = api.put("/v1/colors/" + id_, {"name": "green", "rgb": "#0f0"}, o)
    reply.expect(201)
    assert reply.headers.get("Location").endswith("/v1/colors/" + id_)
    assert s(api.get("/v1/colors/" + id_, o).expect(200), "name") == "GREEN"


def test_a_duplicate_name_is_a_conflict_without_body(api):
    o = api.signup("Loja A")
    api.post("/v1/colors", {"name": "red", "rgb": "#f00"}, o).expect(201)
    reply = api.post("/v1/colors", {"name": "red", "rgb": "#e00"}, o)
    reply.expect(409)
    assert len(reply.body) == 0


def test_list_filters_sorts_pages_and_counts(api):
    o = api.signup("Loja A")
    for name in ("Ford", "Fiat", "Volkswagen", "Chevrolet"):
        api.post("/v1/brands", {"name": name}, o).expect(201)
    assert all_of(api.get("/v1/brands?sort=name", o).expect(200), "name") == ["CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN"]
    page = api.get("/v1/brands?sort=-name&page=0&size=2", o)
    assert all_of(page.expect(200), "name") == ["VOLKSWAGEN", "FORD"]
    assert page.headers.get("X-Total-Count") == "4"
    link = page.headers.get("Link")
    assert 'rel="next"' in link and 'rel="last"' in link and 'rel="prev' not in link
    assert sorted(all_of(api.get("/v1/brands?name:startswith=f", o).expect(200), "name")) == ["FIAT", "FORD"]
    assert all_of(api.get("/v1/brands?name:contains=WAG", o).expect(200), "name") == ["VOLKSWAGEN"]
    assert all_of(api.get("/v1/brands?name=fiat", o).expect(200), "name") == ["FIAT"]
    assert "FIAT" not in all_of(api.get("/v1/brands?name:ne=Fiat", o).expect(200), "name")
    assert all_of(api.get("/v1/brands?name:in=FIAT&name:in=ford&sort=name", o).expect(200), "name") == ["FIAT", "FORD"]
    assert api.get("/v1/brands/count", o).text() == "4"
    # Brands search no field: q is ignored
    assert len(api.get("/v1/brands?q=olks", o).expect(200)) == 4
    assert all_of(api.get("/v1/brands?sort=-createdAt&size=1", o).expect(200), "name") == ["CHEVROLET"]


def test_a_brand_keeps_its_models(api):
    o = api.signup("Loja A")
    id_ = api.create(o, "/v1/brands", {"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]})
    brand = api.get("/v1/brands/" + id_, o).expect(200)
    assert all_of(at(brand, "models"), "name") == ["UNO", "PALIO"]
    # Models with an id are kept, without one created, missing ones deleted
    uno = at(brand, "models[0]")
    api.put("/v1/brands/" + id_, {"name": "Fiat", "models": [uno, {"name": "Mobi"}]}, o).expect(204)
    brand = api.get("/v1/brands/" + id_, o).expect(200)
    assert all_of(at(brand, "models"), "name") == ["UNO", "MOBI"]
    assert s(brand, "models[0].id") == s(uno, "id")
    assert all_of(api.get(f"/v1/brands/{id_}/revisions", o).expect(200), "type") == ["create", "update"]
    # An unchanged update is not history
    same = api.get("/v1/brands/" + id_, o).expect(200)
    api.put("/v1/brands/" + id_, same, o).expect(204)
    assert len(api.get(f"/v1/brands/{id_}/revisions", o).expect(200)) == 2


def test_a_new_model_may_take_the_name_of_one_that_leaves(api):
    o = api.signup("Loja A")
    id_ = api.create(o, "/v1/brands", {"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]})
    uno = at(api.get("/v1/brands/" + id_, o).expect(200), "models[0]")
    # Every model sent without its id: the stored ones leave and new ones take their names
    api.put("/v1/brands/" + id_, {"name": "Fiat", "models": [{"name": "Uno"}, {"name": "Palio"}]}, o).expect(204)
    brand = api.get("/v1/brands/" + id_, o).expect(200)
    assert all_of(at(brand, "models"), "name") == ["UNO", "PALIO"]
    assert s(brand, "models[0].id") != s(uno, "id")
    # A rename frees the old name for a new model of the same request
    uno, palio = at(brand, "models[0]"), at(brand, "models[1]")
    renamed = dict(palio, name="Palio Weekend")
    api.put("/v1/brands/" + id_, {"name": "Fiat", "models": [uno, renamed, {"name": "Palio"}]}, o).expect(204)
    brand = api.get("/v1/brands/" + id_, o).expect(200)
    assert all_of(at(brand, "models"), "name") == ["UNO", "PALIO WEEKEND", "PALIO"]
    assert s(brand, "models[1].id") == s(palio, "id")


def test_deleted_records_go_to_the_trash_and_come_back(api):
    o = api.signup("Loja A")
    id_ = api.create(o, "/v1/stores", {"name": "Filial"})
    api.put("/v1/stores/" + id_, {"name": "Filial Centro"}, o).expect(204)
    api.delete("/v1/stores/" + id_, o).expect(204)
    trash = api.get("/v1/stores/trash", o).expect(200)
    assert id_ in all_of(trash, "data.id")
    assert "FILIAL CENTRO" in all_of(trash, "data.name")
    restored = api.send("POST", f"/v1/stores/{id_}/restore", raw="null", token=o.access).expect(200)
    assert s(restored, "name") == "FILIAL CENTRO"
    api.get("/v1/stores/" + id_, o).expect(200)
    assert id_ not in all_of(api.get("/v1/stores/trash", o).expect(200), "data.id")
    # Restoring a record that exists is a conflict without body
    reply = api.send("POST", f"/v1/stores/{id_}/restore", token=o.access)
    reply.expect(409)
    assert len(reply.body) == 0
    assert all_of(api.get(f"/v1/stores/{id_}/revisions", o).expect(200), "type") == [
        "create",
        "update",
        "delete",
        "create",
    ]
    # The head office of the signup has no history (the seed is not audited); an unknown id is 404
    matriz = s(api.get("/v1/stores?name=MATRIZ", o).expect(200), "[0].id")
    assert api.get(f"/v1/stores/{matriz}/revisions", o).expect(200) == []
    api.get(f"/v1/stores/{uuid_v7()}/revisions", o).expect(404)
    api.send("POST", f"/v1/stores/{uuid_v7()}/restore", raw="null", token=o.access).problem(404, "not_found")


def test_bodies_are_validated(api):
    o = api.signup("Loja A")
    api.post("/v1/colors", {"rgb": "#fff"}, o).invalid("name")
    api.send("POST", "/v1/colors", raw='{"name": null}', token=o.access).invalid("name")
    api.post("/v1/colors", {"name": " "}, o).invalid("name")
    api.post("/v1/colors", {"name": "x" * 256}, o).invalid("name")
    api.post("/v1/colors", {"name": "red", "rgb": "vermelho"}, o).invalid("rgb")
    api.put("/v1/colors/" + uuid_v7(), {"name": "red", "rgb": "#ff"}, o).invalid("rgb")
    api.post("/v1/brands", {"name": "Fiat", "models": [{"name": ""}]}, o).invalid("models[0].name")
    api.post("/v1/stores", {"name": "Matriz 2", "cnpj": "11111111111111"}, o).invalid("cnpj")
    # rgb is optional, and #rgb, #rrggbb and #rrggbbaa are taken
    for rgb in ("#fff", "#00ff00", "#00ff0080"):
        api.post("/v1/colors", {"name": "cor " + rgb, "rgb": rgb}, o).expect(201)
    api.post("/v1/colors", {"name": "sem rgb"}, o).expect(201)


def test_the_store_cnpj_is_kept_without_punctuation(api):
    o = api.signup("Loja A")
    c = numeric_cnpj()
    formatted = f"{c[:2]}.{c[2:5]}.{c[5:8]}/{c[8:12]}-{c[12:]}"
    assert s(api.post("/v1/stores", {"name": "Filial", "cnpj": formatted}, o).expect(201), "cnpj") == c
    assert at(api.post("/v1/stores", {"name": "Sem CNPJ", "cnpj": ""}, o).expect(201), "cnpj") is None


def test_json_responses_are_compressed(api):
    o = api.signup("Loja A")
    for i in range(40):
        api.post("/v1/colors", {"name": f"color {i}", "rgb": f"#{i:06x}"}, o).expect(201)
    reply = api.send("GET", "/v1/colors?size=40", token=o.access, headers={"Accept-Encoding": "gzip"})
    assert reply.status == 200
    assert reply.headers.get("Content-Encoding") == "gzip"
