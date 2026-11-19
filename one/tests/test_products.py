"""Categories and products (docs/04 §5), from e2e/products_test.go"""

from tests.conftest import all_of, at, json_of, s, uuid_v7


def product(api, session, sku: str, price) -> dict:
    return {"sku": sku, "name": "Produto " + sku, "unitId": api.unit_id(session, "UN"), "salePrice": price}


def test_categories_form_a_tree_of_three_levels(api):
    o = api.signup("Loja A")
    c = "/v1/product-categories"
    parts = api.create(o, c, {"name": "Peças e Acessórios"})
    assert s(api.get(f"{c}/{parts}", o).expect(200), "slug") == "pecas-e-acessorios"
    engine = api.create(o, c, {"name": "Motor", "parentId": parts})
    filters = api.create(o, c, {"name": "Filtros", "parentId": engine})
    body = api.post(c, {"name": "Óleo", "parentId": filters}, o).problem(422, "validation_error")
    assert s(body, "errors.parentId[0]") == "Máximo de 3 níveis."
    # A category is never under itself or one of its children
    api.put(f"{c}/{parts}", {"name": "Peças e Acessórios", "parentId": filters}, o).invalid("parentId")
    api.post(c, {"name": "X", "parentId": uuid_v7()}, o).invalid("parentId")
    api.post(c, {"name": "X", "slug": "Com Espaço"}, o).invalid("slug")
    tree = api.get(f"{c}/tree", o).expect(200)
    assert all_of(tree, "data.name") == ["Peças e Acessórios"]
    assert s(tree, "[0].children[0].children[0].data.name") == "Filtros"
    assert all_of(api.get(f"{c}?parentId={parts}", o).expect(200), "name") == ["Motor"]
    # A category with children cannot be deleted
    api.delete(f"{c}/{parts}", o).expect(409)
    # Its image
    category = api.upload("PUT", f"{c}/{filters}/image", o, "c.png").expect(200)
    assert f"{o.company_id}/categories/{filters}/" in s(category, "imageUrl"), json_of(category)
    assert "imagePath" not in category
    # A PUT keeps the image
    api.put(f"{c}/{filters}", {"name": "Filtros de óleo", "parentId": engine}, o).expect(204)
    category = api.get(f"{c}/{filters}", o).expect(200)
    assert isinstance(at(category, "imageUrl"), str), "the image stays"
    # A blank slug comes from the name again
    assert s(category, "slug") == "filtros-de-oleo"
    api.delete(f"{c}/{filters}/image", o).expect(204)
    assert at(api.get(f"{c}/{filters}", o).expect(200), "imageUrl") is None
    api.upload("PUT", f"{c}/{uuid_v7()}/image", o, "c.png").problem(404, "not_found")


def test_products_are_searched_and_looked_up(api):
    o = api.signup("Loja A")
    parts = api.create(o, "/v1/product-categories", {"name": "Peças"})
    filters = api.create(o, "/v1/product-categories", {"name": "Filtros", "parentId": parts})
    oil_body = product(api, o, "oleo-5w30", "49.90") | {"barcode": "7891000315507", "categoryId": filters}
    oil = api.create(o, "/v1/products", oil_body)
    filter_ = api.create(o, "/v1/products", product(api, o, "FILTRO-1", "19.90"))
    service = api.create(o, "/v1/products", product(api, o, "TROCA", "80.00") | {"kind": "service"})
    created = api.get("/v1/products/" + oil, o).expect(200)
    assert s(created, "sku") == "OLEO-5W30"
    assert s(created, "salePrice") == "49.90"
    assert s(created, "costPrice") == "0.0000"
    assert at(created, "tags") == []
    assert at(api.get("/v1/products/" + service, o).expect(200), "controlsStock") is False
    assert s(api.get("/v1/products/lookup?code=7891000315507", o).expect(200), "id") == oil
    assert s(api.get("/v1/products/lookup?code=filtro-1", o).expect(200), "id") == filter_
    api.get("/v1/products/lookup?code=000", o).expect(404)
    api.get("/v1/products/lookup", o).invalid("code")
    assert all_of(api.get("/v1/products?q=OLEO", o).expect(200), "id") == [oil]
    assert all_of(api.get("/v1/products?kind=service", o).expect(200), "id") == [service]
    # categoryId includes the subcategories
    assert all_of(api.get(f"/v1/products?categoryId={parts}", o).expect(200), "id") == [oil]
    api.get("/v1/products?categoryId=abc", o).problem(400, "bad_request")
    assert all_of(api.get("/v1/products?salePrice:gte=20&sort=salePrice", o).expect(200), "id") == [oil, service]
    assert all_of(api.get("/v1/products?salePrice:lt=20", o).expect(200), "id") == [filter_]
    # The unit and the category are in use
    api.delete("/v1/units/" + api.unit_id(o, "UN"), o).expect(409)
    api.delete("/v1/product-categories/" + filters, o).expect(409)


def test_products_are_validated(api):
    o = api.signup("Loja A")
    api.post("/v1/products", product(api, o, "P1", "10") | {"barcode": "7891000315508"}, o).invalid("barcode")
    api.post("/v1/products", product(api, o, "P1", "10") | {"unitId": uuid_v7()}, o).invalid("unitId")
    api.post("/v1/products", product(api, o, "P1", "-1"), o).invalid("salePrice")
    api.post("/v1/products", product(api, o, "P1", "10") | {"ncm": "123"}, o).invalid("ncm")
    api.post("/v1/products", product(api, o, "P1", "10") | {"tags": ["ok", " "]}, o).invalid("tags[1].<list element>")
    api.post("/v1/products", product(api, o, "P1", "10") | {"minStock": "5", "maxStock": "2"}, o).invalid("maxStock")
    api.create(o, "/v1/products", product(api, o, "P1", "10"))
    api.post("/v1/products", product(api, o, "p1", "12"), o).expect(409)


def test_the_cost_is_only_for_who_may_see_it(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    body = product(api, o, "P1", "10") | {"costPrice": "6.1234"}
    id_ = api.create(o, "/v1/products", body)
    found = api.get("/v1/products/" + id_, o).expect(200)
    assert s(found, "costPrice") == "6.1234"
    assert s(found, "averageCost") == "0.0000"
    found = api.get("/v1/products/" + id_, seller).expect(200)
    assert at(found, "costPrice") is None and at(found, "averageCost") is None, json_of(found)
    assert at(api.get("/v1/products", seller).expect(200), "[0].costPrice") is None
    # averageCost is kept by the stock
    body |= {"averageCost": "99", "salePrice": "11"}
    api.put("/v1/products/" + id_, body, o).expect(204)
    found = api.get("/v1/products/" + id_, o).expect(200)
    assert s(found, "averageCost") == "0.0000"
    assert s(found, "salePrice") == "11.00"
    # A null cost keeps the stored one
    body["costPrice"] = None
    api.put("/v1/products/" + id_, body, o).expect(204)
    assert s(api.get("/v1/products/" + id_, o).expect(200), "costPrice") == "6.1234"


def test_prices_change_in_bulk(api):
    o = api.signup("Loja A")
    a = api.create(o, "/v1/products", product(api, o, "A", "10.00"))
    b = api.create(o, "/v1/products", product(api, o, "B", "19.99"))
    c = api.create(o, "/v1/products", product(api, o, "C", "5.00"))
    bulk = "/v1/products/bulk-price"
    assert api.post(bulk, {"productIds": [a, b], "mode": "percent", "value": "10"}, o).expect(200) == {"updated": 2}

    def price(id_):
        return s(api.get("/v1/products/" + id_, o).expect(200), "salePrice")

    assert price(a) == "11.00"
    assert price(b) == "21.99"
    assert price(c) == "5.00"
    api.post(bulk, {"productIds": [c], "mode": "fixed", "value": "-6"}, o).invalid("value")
    api.post(bulk, {"mode": "fixed", "value": "1"}, o).invalid("productIds")
    api.post(bulk, {"productIds": [c], "mode": "x", "value": "1"}, o).invalid("mode")
    # By category, with its subcategories
    parts = api.create(o, "/v1/product-categories", {"name": "Peças"})
    d = api.create(o, "/v1/products", product(api, o, "D", "1.00") | {"categoryId": parts})
    api.post(bulk, {"categoryId": parts, "mode": "fixed", "value": 0.5}, o).expect(200)
    assert price(d) == "1.50"
    assert all_of(api.get(f"/v1/products/{d}/revisions", o).expect(200), "type") == ["create", "update"]


def test_products_have_an_image_and_a_gallery(api):
    o = api.signup("Loja A")
    id_ = api.create(o, "/v1/products", product(api, o, "P1", "10"))
    p = f"/v1/products/{id_}"
    image = api.upload("PUT", f"{p}/image", o, "p.png").expect(200)
    assert isinstance(at(image, "imageUrl"), str) and isinstance(at(image, "imageThumbUrl"), str), json_of(image)
    first = api.upload("POST", f"{p}/images", o, "1.png").expect(201)
    assert at(first, "sortOrder") == 0
    assert isinstance(at(first, "url"), str)
    second = api.upload("POST", f"{p}/images", o, "2.png", "altText", "Lateral").expect(201)
    assert at(second, "sortOrder") == 1
    assert s(second, "altText") == "Lateral"
    first_id, second_id = s(first, "id"), s(second, "id")
    order = api.put(f"{p}/images/order", {"imageIds": [second_id, first_id]}, o).expect(200)
    assert all_of(order, "id") == [second_id, first_id]
    api.put(f"{p}/images/order", {"imageIds": [second_id]}, o).invalid("imageIds")
    api.delete(f"{p}/images/{second_id}", o).expect(204)
    api.delete(f"{p}/images/{second_id}", o).expect(404)
    assert all_of(api.get(f"{p}/images", o).expect(200), "id") == [first_id]
    # The gallery goes with the product; the main image comes back with a restore
    api.delete(p, o).expect(204)
    restored = api.send("POST", f"{p}/restore", raw="null", token=o.access).expect(200)
    assert isinstance(at(restored, "imageUrl"), str), "the image comes back"
    assert api.get(f"{p}/images", o).expect(200) == []
    api.get(f"/v1/products/{uuid_v7()}/images", o).problem(404, "not_found")


def test_a_product_of_another_company_is_never_referenced(api):
    a, b = api.signup("Loja A"), api.signup("Loja B")
    category = api.create(a, "/v1/product-categories", {"name": "Categoria de A"})
    product_b = api.create(b, "/v1/products", product(api, b, "B1", "1"))
    body = api.get("/v1/products/" + product_b, b).expect(200)
    body["categoryId"] = category
    api.put("/v1/products/" + product_b, body, b).invalid("categoryId")
