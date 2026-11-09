package e2e_test

// Categories and products (04 §5)

import (
	"errors"
	"strings"
	"testing"

	"github.com/jackc/pgx/v5/pgconn"
)

func product(api *API, session *Session, sku string, price any) M {
	return M{"sku": sku, "name": "Produto " + sku, "unitId": api.unitID(session, "UN"), "salePrice": price}
}

func upload(name string) form { return fileForm(pngImage(), name, "image/png") }

func TestCategoriesFormATreeOfThreeLevels(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	parts := api.create(o, "/v1/product-categories", M{"name": "Peças e Acessórios"})
	eq(t, s(t, api.get("/v1/product-categories/"+parts, o).Expect(200), "slug"), "pecas-e-acessorios")
	engine := api.create(o, "/v1/product-categories", M{"name": "Motor", "parentId": parts})
	filters := api.create(o, "/v1/product-categories", M{"name": "Filtros", "parentId": engine})
	body := api.post("/v1/product-categories", M{"name": "Óleo", "parentId": filters}, o).Problem(422, "validation_error")
	eqList(t, fieldErrors(t, body)["parentId"], "Máximo de 3 níveis.")
	// A category is never under itself or one of its children
	api.put("/v1/product-categories/"+parts, M{"name": "Peças e Acessórios", "parentId": filters}, o).Invalid("parentId")
	api.post("/v1/product-categories", M{"name": "X", "parentId": uuidV7()}, o).Invalid("parentId")
	api.post("/v1/product-categories", M{"name": "X", "slug": "Com Espaço"}, o).Invalid("slug")
	tree := api.get("/v1/product-categories/tree", o).Expect(200)
	eqList(t, all(t, tree, "data.name"), "Peças e Acessórios")
	eq(t, s(t, tree, "[0].children[0].children[0].data.name"), "Filtros")
	eqList(t, all(t, api.get("/v1/product-categories?parentId="+parts, o).Expect(200), "name"), "Motor")
	// A category with children cannot be deleted
	api.delete("/v1/product-categories/"+parts, o).Expect(409)
	// Its image
	category := api.send("PUT", "/v1/product-categories/"+filters+"/image", upload("c.png"), o.Access).Expect(200)
	truth(t, strings.Contains(s(t, category, "imageUrl"), o.CompanyID+"/categories/"+filters+"/"), jsonOf(category))
	_, has := category.(map[string]any)["imagePath"]
	truth(t, !has, "imagePath in the answer")
	// A PUT keeps the image
	api.put("/v1/product-categories/"+filters, M{"name": "Filtros de óleo", "parentId": engine}, o).Expect(204)
	category = api.get("/v1/product-categories/"+filters, o).Expect(200)
	_, ok := at(category, "imageUrl").(string)
	truth(t, ok, "the image stays")
	// A blank slug comes from the name again
	eq(t, s(t, category, "slug"), "filtros-de-oleo")
	api.delete("/v1/product-categories/"+filters+"/image", o).Expect(204)
	truth(t, at(api.get("/v1/product-categories/"+filters, o).Expect(200), "imageUrl") == nil, "no image")
	api.send("PUT", "/v1/product-categories/"+uuidV7()+"/image", upload("c.png"), o.Access).Problem(404, "not_found")
}

func TestProductsAreSearchedAndLookedUp(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	parts := api.create(o, "/v1/product-categories", M{"name": "Peças"})
	filters := api.create(o, "/v1/product-categories", M{"name": "Filtros", "parentId": parts})
	oilBody := product(api, o, "oleo-5w30", "49.90")
	oilBody["barcode"] = "7891000315507"
	oilBody["categoryId"] = filters
	oil := api.create(o, "/v1/products", oilBody)
	filter := api.create(o, "/v1/products", product(api, o, "FILTRO-1", "19.90"))
	serviceBody := product(api, o, "TROCA", "80.00")
	serviceBody["kind"] = "service"
	service := api.create(o, "/v1/products", serviceBody)
	created := api.get("/v1/products/"+oil, o).Expect(200)
	eq(t, s(t, created, "sku"), "OLEO-5W30")
	eq(t, s(t, created, "salePrice"), "49.90")
	eq(t, s(t, created, "costPrice"), "0.0000")
	eqJSON(t, at(created, "tags"), `[]`)
	eqJSON(t, at(api.get("/v1/products/"+service, o).Expect(200), "controlsStock"), `false`)
	eq(t, s(t, api.get("/v1/products/lookup?code=7891000315507", o).Expect(200), "id"), oil)
	eq(t, s(t, api.get("/v1/products/lookup?code=filtro-1", o).Expect(200), "id"), filter)
	api.get("/v1/products/lookup?code=000", o).Expect(404)
	api.get("/v1/products/lookup", o).Invalid("code")
	eqList(t, all(t, api.get("/v1/products?q=OLEO", o).Expect(200), "id"), oil)
	eqList(t, all(t, api.get("/v1/products?kind=service", o).Expect(200), "id"), service)
	// categoryId includes the subcategories
	eqList(t, all(t, api.get("/v1/products?categoryId="+parts, o).Expect(200), "id"), oil)
	api.get("/v1/products?categoryId=abc", o).Problem(400, "bad_request")
	eqList(t, all(t, api.get("/v1/products?salePrice:gte=20&sort=salePrice", o).Expect(200), "id"), oil, service)
	eqList(t, all(t, api.get("/v1/products?salePrice:lt=20", o).Expect(200), "id"), filter)
	// The unit and the category are in use
	api.delete("/v1/units/"+api.unitID(o, "UN"), o).Expect(409)
	api.delete("/v1/product-categories/"+filters, o).Expect(409)
}

func TestProductsAreValidated(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	body := product(api, o, "P1", "10")
	body["barcode"] = "7891000315508"
	api.post("/v1/products", body, o).Invalid("barcode")
	body = product(api, o, "P1", "10")
	body["unitId"] = uuidV7()
	api.post("/v1/products", body, o).Invalid("unitId")
	api.post("/v1/products", product(api, o, "P1", "-1"), o).Invalid("salePrice")
	body = product(api, o, "P1", "10")
	body["ncm"] = "123"
	api.post("/v1/products", body, o).Invalid("ncm")
	body = product(api, o, "P1", "10")
	body["tags"] = A{"ok", " "}
	api.post("/v1/products", body, o).Invalid("tags[1].<list element>")
	body = product(api, o, "P1", "10")
	body["minStock"], body["maxStock"] = "5", "2"
	api.post("/v1/products", body, o).Invalid("maxStock")
	api.create(o, "/v1/products", product(api, o, "P1", "10"))
	api.post("/v1/products", product(api, o, "p1", "12"), o).Expect(409)
}

func TestTheCostIsOnlyForWhoMaySeeIt(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	body := product(api, o, "P1", "10")
	body["costPrice"] = "6.1234"
	id := api.create(o, "/v1/products", body)
	found := api.get("/v1/products/"+id, o).Expect(200)
	eq(t, s(t, found, "costPrice"), "6.1234")
	eq(t, s(t, found, "averageCost"), "0.0000")
	found = api.get("/v1/products/"+id, seller).Expect(200)
	truth(t, at(found, "costPrice") == nil && at(found, "averageCost") == nil, jsonOf(found))
	truth(t, at(api.get("/v1/products", seller).Expect(200), "[0].costPrice") == nil, "the list hides the cost")
	// averageCost is kept by the stock
	body["averageCost"], body["salePrice"] = "99", "11"
	api.put("/v1/products/"+id, body, o).Expect(204)
	found = api.get("/v1/products/"+id, o).Expect(200)
	eq(t, s(t, found, "averageCost"), "0.0000")
	eq(t, s(t, found, "salePrice"), "11.00")
	// A null cost keeps the stored one
	body["costPrice"] = nil
	api.put("/v1/products/"+id, body, o).Expect(204)
	eq(t, s(t, api.get("/v1/products/"+id, o).Expect(200), "costPrice"), "6.1234")
}

func TestPricesChangeInBulk(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := api.create(o, "/v1/products", product(api, o, "A", "10.00"))
	b := api.create(o, "/v1/products", product(api, o, "B", "19.99"))
	c := api.create(o, "/v1/products", product(api, o, "C", "5.00"))
	eqJSON(t, api.post("/v1/products/bulk-price", M{"productIds": A{a, b}, "mode": "percent", "value": "10"}, o).Expect(200), `{"updated": 2}`)
	price := func(id string) string { return s(t, api.get("/v1/products/"+id, o).Expect(200), "salePrice") }
	eq(t, price(a), "11.00")
	eq(t, price(b), "21.99")
	eq(t, price(c), "5.00")
	api.post("/v1/products/bulk-price", M{"productIds": A{c}, "mode": "fixed", "value": "-6"}, o).Invalid("value")
	api.post("/v1/products/bulk-price", M{"mode": "fixed", "value": "1"}, o).Invalid("productIds")
	api.post("/v1/products/bulk-price", M{"productIds": A{c}, "mode": "x", "value": "1"}, o).Invalid("mode")
	// By category, with its subcategories
	parts := api.create(o, "/v1/product-categories", M{"name": "Peças"})
	body := product(api, o, "D", "1.00")
	body["categoryId"] = parts
	d := api.create(o, "/v1/products", body)
	api.post("/v1/products/bulk-price", M{"categoryId": parts, "mode": "fixed", "value": 0.5}, o).Expect(200)
	eq(t, price(d), "1.50")
	eqList(t, all(t, api.get("/v1/products/"+d+"/revisions", o).Expect(200), "type"), "create", "update")
}

func TestProductsHaveAnImageAndAGallery(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/products", product(api, o, "P1", "10"))
	image := api.send("PUT", "/v1/products/"+id+"/image", upload("p.png"), o.Access).Expect(200)
	_, ok1 := at(image, "imageUrl").(string)
	_, ok2 := at(image, "imageThumbUrl").(string)
	truth(t, ok1 && ok2, jsonOf(image))
	first := api.send("POST", "/v1/products/"+id+"/images", upload("1.png"), o.Access).Expect(201)
	eqJSON(t, at(first, "sortOrder"), `0`)
	_, ok := at(first, "url").(string)
	truth(t, ok, "url")
	second := api.send("POST", "/v1/products/"+id+"/images", fileForm(pngImage(), "2.png", "image/png", "altText", "Lateral"), o.Access).Expect(201)
	eqJSON(t, at(second, "sortOrder"), `1`)
	eq(t, s(t, second, "altText"), "Lateral")
	firstID, secondID := s(t, first, "id"), s(t, second, "id")
	order := api.put("/v1/products/"+id+"/images/order", M{"imageIds": A{secondID, firstID}}, o).Expect(200)
	eqList(t, all(t, order, "id"), secondID, firstID)
	api.put("/v1/products/"+id+"/images/order", M{"imageIds": A{secondID}}, o).Invalid("imageIds")
	api.delete("/v1/products/"+id+"/images/"+secondID, o).Expect(204)
	api.delete("/v1/products/"+id+"/images/"+secondID, o).Expect(404)
	eqList(t, all(t, api.get("/v1/products/"+id+"/images", o).Expect(200), "id"), firstID)
	// The gallery goes with the product; the main image comes back with a restore
	api.delete("/v1/products/"+id, o).Expect(204)
	_, ok = at(api.send("POST", "/v1/products/"+id+"/restore", rawJSON("null"), o.Access).Expect(200), "imageUrl").(string)
	truth(t, ok, "the image comes back")
	eqJSON(t, api.get("/v1/products/"+id+"/images", o).Expect(200), `[]`)
	api.get("/v1/products/"+uuidV7()+"/images", o).Problem(404, "not_found")
}

func TestAProductOfAnotherCompanyIsNeverReferenced(t *testing.T) {
	api := start(t)
	a, b := api.signup("Loja A"), api.signup("Loja B")
	category := api.create(a, "/v1/product-categories", M{"name": "Categoria de A"})
	productB := api.create(b, "/v1/products", product(api, b, "B1", "1"))
	body := api.get("/v1/products/"+productB, b).Expect(200).(map[string]any)
	body["categoryId"] = category
	api.put("/v1/products/"+productB, body, b).Invalid("categoryId")
	// Past the API too: the foreign key is by company (tenant_id, category_id), so a category
	// of A is no category of B
	ctx := t.Context()
	tx, err := shared.admin.Begin(ctx)
	if err != nil {
		t.Fatal(err)
	}
	defer tx.Rollback(ctx)
	asCompany(t, tx, b.CompanyID)
	_, err = tx.Exec(ctx, "update product set category_id = $1 where id = $2", category, productB)
	var pgErr *pgconn.PgError
	truth(t, errors.As(err, &pgErr) && pgErr.Code == "23503", "a foreign key violation: ", err)
}
