package e2e_test

// The CRUD of the resources on colors, brands and stores (02 §8.1)

import (
	"bytes"
	"compress/gzip"
	"fmt"
	"io"
	"maps"
	"slices"
	"sort"
	"strings"
	"testing"
)

func TestCRUDOfAColor(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	reply := api.post("/v1/colors", M{"name": "red", "rgb": "#f00"}, o)
	created := reply.Expect(201)
	truth(t, strings.Contains(reply.Header.Get("Location"), "/v1/colors/"), reply.Header)
	id := reply.LocationID()
	eq(t, s(t, created, "id"), id)
	// The audit columns are filters and sorts, not part of the answer
	_, has := created.(map[string]any)["createdAt"]
	truth(t, !has, "createdAt in the answer")
	eq(t, s(t, api.get("/v1/colors/"+id, o).Expect(200), "name"), "RED")
	api.put("/v1/colors/"+id, M{"name": "dark red", "rgb": "#800"}, o).Expect(204)
	eq(t, s(t, api.get("/v1/colors/"+id, o).Expect(200), "name"), "DARK RED")
	api.delete("/v1/colors/"+id, o).Expect(204)
	api.get("/v1/colors/"+id, o).Expect(404)
}

func TestPutCreatesWhenTheIDIsNew(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := uuidV7()
	reply := api.put("/v1/colors/"+id, M{"name": "green", "rgb": "#0f0"}, o)
	reply.Expect(201)
	truth(t, strings.HasSuffix(reply.Header.Get("Location"), "/v1/colors/"+id), reply.Header)
	eq(t, s(t, api.get("/v1/colors/"+id, o).Expect(200), "name"), "GREEN")
}

func TestADuplicateNameIsAConflictWithoutBody(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	api.post("/v1/colors", M{"name": "red", "rgb": "#f00"}, o).Expect(201)
	reply := api.post("/v1/colors", M{"name": "red", "rgb": "#e00"}, o)
	reply.Expect(409)
	eq(t, len(reply.Body), 0)
}

func TestListFiltersSortsPagesAndCounts(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	for _, name := range []string{"Ford", "Fiat", "Volkswagen", "Chevrolet"} {
		api.post("/v1/brands", M{"name": name}, o).Expect(201)
	}
	eqList(t, all(t, api.get("/v1/brands?sort=name", o).Expect(200), "name"), "CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN")
	page := api.get("/v1/brands?sort=-name&page=0&size=2", o)
	eqList(t, all(t, page.Expect(200), "name"), "VOLKSWAGEN", "FORD")
	eq(t, page.Header.Get("X-Total-Count"), "4")
	link := page.Header.Get("Link")
	truth(t, strings.Contains(link, `rel="next"`) && strings.Contains(link, `rel="last"`) && !strings.Contains(link, `rel="prev`), link)
	names := all(t, api.get("/v1/brands?name:startswith=f", o).Expect(200), "name")
	sort.Strings(names)
	eqList(t, names, "FIAT", "FORD")
	eqList(t, all(t, api.get("/v1/brands?name:contains=WAG", o).Expect(200), "name"), "VOLKSWAGEN")
	eqList(t, all(t, api.get("/v1/brands?name=fiat", o).Expect(200), "name"), "FIAT")
	truth(t, !slices.Contains(all(t, api.get("/v1/brands?name:ne=Fiat", o).Expect(200), "name"), "FIAT"), "name:ne")
	eqList(t, all(t, api.get("/v1/brands?name:in=FIAT&name:in=ford&sort=name", o).Expect(200), "name"), "FIAT", "FORD")
	eq(t, api.get("/v1/brands/count", o).Text(), "4")
	// Brands search no field: q is ignored
	eq(t, len(arr(t, api.get("/v1/brands?q=olks", o).Expect(200))), 4)
	eqList(t, all(t, api.get("/v1/brands?sort=-createdAt&size=1", o).Expect(200), "name"), "CHEVROLET")
}

func TestABrandKeepsItsModels(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/brands", M{"name": "Fiat", "models": A{M{"name": "Uno"}, M{"name": "Palio"}}})
	brand := api.get("/v1/brands/"+id, o).Expect(200)
	eqList(t, all(t, at(brand, "models"), "name"), "UNO", "PALIO")
	// Models with an id are kept, without one created, missing ones deleted
	uno := at(brand, "models[0]")
	api.put("/v1/brands/"+id, M{"name": "Fiat", "models": A{uno, M{"name": "Mobi"}}}, o).Expect(204)
	brand = api.get("/v1/brands/"+id, o).Expect(200)
	eqList(t, all(t, at(brand, "models"), "name"), "UNO", "MOBI")
	eq(t, s(t, brand, "models[0].id"), s(t, uno, "id"))
	eqList(t, all(t, api.get("/v1/brands/"+id+"/revisions", o).Expect(200), "type"), "create", "update")
	// An unchanged update is not history
	same := api.get("/v1/brands/"+id, o).Expect(200)
	api.put("/v1/brands/"+id, same, o).Expect(204)
	eq(t, len(arr(t, api.get("/v1/brands/"+id+"/revisions", o).Expect(200))), 2)
}

func TestANewModelMayTakeTheNameOfOneThatLeaves(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/brands", M{"name": "Fiat", "models": A{M{"name": "Uno"}, M{"name": "Palio"}}})
	uno := at(api.get("/v1/brands/"+id, o).Expect(200), "models[0]")
	// Every model sent without its id: the stored ones leave and new ones take their names
	api.put("/v1/brands/"+id, M{"name": "Fiat", "models": A{M{"name": "Uno"}, M{"name": "Palio"}}}, o).Expect(204)
	brand := api.get("/v1/brands/"+id, o).Expect(200)
	eqList(t, all(t, at(brand, "models"), "name"), "UNO", "PALIO")
	truth(t, s(t, brand, "models[0].id") != s(t, uno, "id"), "a new model")
	// A rename frees the old name for a new model of the same request
	uno, palio := at(brand, "models[0]"), at(brand, "models[1]")
	renamed := maps.Clone(palio.(map[string]any))
	renamed["name"] = "Palio Weekend"
	api.put("/v1/brands/"+id, M{"name": "Fiat", "models": A{uno, renamed, M{"name": "Palio"}}}, o).Expect(204)
	brand = api.get("/v1/brands/"+id, o).Expect(200)
	eqList(t, all(t, at(brand, "models"), "name"), "UNO", "PALIO WEEKEND", "PALIO")
	eq(t, s(t, brand, "models[1].id"), s(t, palio, "id"))
}

func TestDeletedRecordsGoToTheTrashAndComeBack(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/stores", M{"name": "Filial"})
	api.put("/v1/stores/"+id, M{"name": "Filial Centro"}, o).Expect(204)
	api.delete("/v1/stores/"+id, o).Expect(204)
	trash := api.get("/v1/stores/trash", o).Expect(200)
	truth(t, slices.Contains(all(t, trash, "data.id"), id), "in the trash")
	truth(t, slices.Contains(all(t, trash, "data.name"), "FILIAL CENTRO"), "the last name")
	eq(t, s(t, api.send("POST", "/v1/stores/"+id+"/restore", rawJSON("null"), o.Access).Expect(200), "name"), "FILIAL CENTRO")
	api.get("/v1/stores/"+id, o).Expect(200)
	truth(t, !slices.Contains(all(t, api.get("/v1/stores/trash", o).Expect(200), "data.id"), id), "out of the trash")
	// Restoring a record that exists is a conflict without body
	reply := api.send("POST", "/v1/stores/"+id+"/restore", nil, o.Access)
	reply.Expect(409)
	eq(t, len(reply.Body), 0)
	eqList(t, all(t, api.get("/v1/stores/"+id+"/revisions", o).Expect(200), "type"), "create", "update", "delete", "create")
	// The head office of the signup has no history (the seed is not audited); an unknown id is 404
	matriz := s(t, api.get("/v1/stores?name=MATRIZ", o).Expect(200), "[0].id")
	eqJSON(t, api.get("/v1/stores/"+matriz+"/revisions", o).Expect(200), `[]`)
	api.get("/v1/stores/"+uuidV7()+"/revisions", o).Expect(404)
	api.send("POST", "/v1/stores/"+uuidV7()+"/restore", rawJSON("null"), o.Access).Problem(404, "not_found")
}

func TestBodiesAreValidated(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	api.post("/v1/colors", M{"rgb": "#fff"}, o).Invalid("name")
	api.send("POST", "/v1/colors", rawJSON(`{"name": null}`), o.Access).Invalid("name")
	api.post("/v1/colors", M{"name": " "}, o).Invalid("name")
	api.post("/v1/colors", M{"name": strings.Repeat("x", 256)}, o).Invalid("name")
	api.post("/v1/colors", M{"name": "red", "rgb": "vermelho"}, o).Invalid("rgb")
	api.put("/v1/colors/"+uuidV7(), M{"name": "red", "rgb": "#ff"}, o).Invalid("rgb")
	api.post("/v1/brands", M{"name": "Fiat", "models": A{M{"name": ""}}}, o).Invalid("models[0].name")
	api.post("/v1/stores", M{"name": "Matriz 2", "cnpj": "11111111111111"}, o).Invalid("cnpj")
	// rgb is optional, and #rgb, #rrggbb and #rrggbbaa are taken
	for _, rgb := range []string{"#fff", "#00ff00", "#00ff0080"} {
		api.post("/v1/colors", M{"name": "cor " + rgb, "rgb": rgb}, o).Expect(201)
	}
	api.post("/v1/colors", M{"name": "sem rgb"}, o).Expect(201)
}

func TestTheStoreCNPJIsKeptWithoutPunctuation(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	c := numericCNPJ()
	formatted := fmt.Sprintf("%s.%s.%s/%s-%s", c[:2], c[2:5], c[5:8], c[8:12], c[12:])
	eq(t, s(t, api.post("/v1/stores", M{"name": "Filial", "cnpj": formatted}, o).Expect(201), "cnpj"), c)
	truth(t, at(api.post("/v1/stores", M{"name": "Sem CNPJ", "cnpj": ""}, o).Expect(201), "cnpj") == nil, "no cnpj")
}

func TestTheStoreHasItsAddressPhotoAndHeadquarters(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	stores := api.get("/v1/stores", o).Expect(200)
	matriz := s(t, stores, "[0].id")
	// The store of the signup is the headquarters; a PUT without the mark keeps it
	eqJSON(t, at(stores, "[0].isHeadquarters"), "true")
	api.put("/v1/stores/"+matriz, M{"name": "Matriz", "phone": "1133334444"}, o).Expect(204)
	eqJSON(t, at(api.get("/v1/stores/"+matriz, o).Expect(200), "isHeadquarters"), "true")
	// The address is checked
	api.post("/v1/stores", M{"name": "Filial", "zipCode": "123"}, o).Invalid("zipCode")
	api.post("/v1/stores", M{"name": "Filial", "state": "XX"}, o).Invalid("state")
	api.post("/v1/stores", M{"name": "Filial", "email": "x"}, o).Invalid("email")
	filial := api.create(o, "/v1/stores", M{"name": "Filial", "email": "Filial@Loja.com", "phone": "1144445555",
		"zipCode": "01310-100", "street": "Av. Paulista", "number": "1000", "district": "Bela Vista", "city": "São Paulo",
		"cityIbgeCode": "3550308", "state": "sp", "stateRegistration": "123456789"})
	got := api.get("/v1/stores/"+filial, o).Expect(200)
	eq(t, s(t, got, "zipCode"), "01310100")
	eq(t, s(t, got, "state"), "SP")
	eq(t, s(t, got, "email"), "filial@loja.com")
	eqJSON(t, at(got, "isHeadquarters"), "false")
	eqJSON(t, at(got, "imageUrl"), "null")
	// One headquarters: marking the branch takes the mark off the other
	changed := obj(t, clone(got))
	changed["isHeadquarters"] = true
	api.put("/v1/stores/"+filial, changed, o).Expect(204)
	eqJSON(t, at(api.get("/v1/stores/"+filial, o).Expect(200), "isHeadquarters"), "true")
	eqJSON(t, at(api.get("/v1/stores/"+matriz, o).Expect(200), "isHeadquarters"), "false")
	// The photo
	photo := api.send("PUT", "/v1/stores/"+filial+"/image", upload("loja.png"), o.Access).Expect(200)
	truth(t, s(t, photo, "imageUrl") != "", "no imageUrl")
	_, hidden := obj(t, photo)["imagePath"]
	truth(t, !hidden, "imagePath in the answer")
	api.send("PUT", "/v1/stores/"+filial+"/image", upload("loja.png"), api.member(o, "seller").Access).Problem(403, "forbidden")
	api.delete("/v1/stores/"+filial+"/image", o).Expect(204)
	eqJSON(t, at(api.get("/v1/stores/"+filial, o).Expect(200), "imageUrl"), "null")
}

func TestJSONResponsesAreCompressed(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	for i := range 40 {
		api.post("/v1/colors", M{"name": fmt.Sprintf("color %d", i), "rgb": fmt.Sprintf("#%06x", i)}, o).Expect(201)
	}
	// With the header set by hand the client keeps the body compressed and the header
	reply := api.send("GET", "/v1/colors?size=40", nil, o.Access, "Accept-Encoding", "gzip")
	eq(t, reply.Status, 200)
	eq(t, reply.Header.Get("Content-Encoding"), "gzip")
	truth(t, strings.Contains(reply.Header.Get("Vary"), "Accept-Encoding"), "Vary: ", reply.Header.Get("Vary"))
	// The same body as the plain one, and much smaller
	plain := api.send("GET", "/v1/colors?size=40", nil, o.Access, "Accept-Encoding", "identity")
	eq(t, plain.Header.Get("Content-Encoding"), "")
	reader, err := gzip.NewReader(bytes.NewReader(reply.Body))
	if err != nil {
		t.Fatal(err)
	}
	unzipped, err := io.ReadAll(reader)
	if err != nil {
		t.Fatal(err)
	}
	eq(t, string(unzipped), string(plain.Body))
	truth(t, len(reply.Body)*3 < len(plain.Body), "gzip ", len(reply.Body), " bytes of ", len(plain.Body))
	// q=0 refuses gzip; an answer under 1 KiB goes as it is
	eq(t, api.send("GET", "/v1/colors?size=40", nil, o.Access, "Accept-Encoding", "gzip;q=0").Header.Get("Content-Encoding"), "")
	small := api.send("GET", "/v1/colors?size=1", nil, o.Access, "Accept-Encoding", "gzip")
	truth(t, len(small.Body) < 1024, "a small page: ", len(small.Body))
	eq(t, small.Header.Get("Content-Encoding"), "")
}
