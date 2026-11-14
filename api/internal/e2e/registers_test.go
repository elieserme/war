package e2e_test

// The registers of phase 1a (04 §5, §6) and the seed of a new company (02 §11)

import "testing"

func count(t *testing.T, company, sql string, args ...any) int64 {
	t.Helper()
	return scalar[int64](t, company, sql, args...)
}

func TestTheSignupSeedsTheCompany(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	units := api.get("/v1/units?sort=code&size=50", o).Expect(200)
	eqList(t, all(t, units, "code"), "CX", "G", "HR", "KG", "L", "M", "M2", "ML", "PAR", "PC", "UN")
	eqJSON(t, at(find(t, units, "code", "KG"), "decimals"), `3`)
	stores := api.get("/v1/stores", o).Expect(200)
	eqList(t, all(t, stores, "name"), "MATRIZ")
	eq(t, s(t, stores, "[0].cnpj"), o.CompanyID)
	warehouses := api.get("/v1/warehouses", o).Expect(200)
	eqList(t, all(t, warehouses, "code"), "D01")
	eqJSON(t, at(warehouses, "[0].isDefault"), `true`)
	eq(t, s(t, warehouses, "[0].storeId"), s(t, stores, "[0].id"))
	// Each company with its own rows
	c := o.CompanyID
	eq(t, count(t, c, "select count(*) from payment_method where tenant_id = @tenant"), int64(7))
	eq(t, count(t, c, "select count(*) from payment_term where tenant_id = @tenant"), int64(4))
	eq(t, count(t, c, "select count(*) from financial_account where tenant_id = @tenant"), int64(3))
	eq(t, count(t, c, "select count(*) from financial_category where tenant_id = @tenant"), int64(19))
	eq(t, count(t, c, "select count(*) from document_sequence where tenant_id = @tenant"), int64(8))
	eq(t, count(t, c, "select count(*) from role where tenant_id = @tenant and is_system"), int64(7))
	eq(t, scalar[string](t, c, `select a.name from payment_method m join financial_account a on a.tenant_id = m.tenant_id and a.id = m.financial_account_id
		where m.tenant_id = @tenant and m.kind = 'cash' and m.allows_change limit 1`), "Caixa da loja")
}

func TestUnitsKeepTheirCodeInUpperCase(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/units", M{"code": "dz", "description": "Dúzia"})
	unit := api.get("/v1/units/"+id, o).Expect(200)
	eq(t, s(t, unit, "code"), "DZ")
	eqJSON(t, at(unit, "decimals"), `0`)
	api.post("/v1/units", M{"code": "DZ", "description": "Outra"}, o).Expect(409)
	api.post("/v1/units", M{"code": "X", "description": "X", "decimals": 5}, o).Invalid("decimals")
	api.post("/v1/units", M{"code": "X", "description": "X", "decimals": nil}, o).Problem(400, "bad_request")
	eqList(t, all(t, api.get("/v1/units?q=d%C3%BAz", o).Expect(200), "code"), "DZ")
	eqList(t, all(t, api.get("/v1/units?decimals:gte=3&sort=code", o).Expect(200), "code"), "KG", "L")
}

func TestAStoreGetsItsDefaultWarehouse(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	store := api.create(o, "/v1/stores", M{"name": "Filial"})
	warehouses := api.get("/v1/warehouses?storeId="+store, o).Expect(200)
	eqList(t, all(t, warehouses, "code"), "D02")
	eq(t, s(t, warehouses, "[0].name"), "Principal")
	eqJSON(t, at(warehouses, "[0].isDefault"), `true`)
	// The warehouses go with the store
	api.delete("/v1/stores/"+store, o).Expect(204)
	eqJSON(t, api.get("/v1/warehouses?storeId="+store, o).Expect(200), `[]`)
}

func TestAStoreHasOneDefaultWarehouse(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	store := api.store(o)
	first := s(t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "[0].id")
	api.post("/v1/warehouses", M{"storeId": uuidV7(), "code": "x", "name": "X"}, o).Invalid("storeId")
	api.post("/v1/warehouses", M{"code": "x", "name": "X"}, o).Invalid("storeId")
	second := api.create(o, "/v1/warehouses", M{"storeId": store, "code": "loja", "name": "Loja"})
	created := api.get("/v1/warehouses/"+second, o).Expect(200)
	eq(t, s(t, created, "code"), "LOJA")
	eqJSON(t, at(created, "isDefault"), `false`)
	eqJSON(t, at(created, "allowSale"), `true`)
	// The code is unique in the company
	api.post("/v1/warehouses", M{"storeId": store, "code": "LOJA", "name": "Outra"}, o).Expect(409)
	// A new default takes the place of the old one
	api.put("/v1/warehouses/"+second, M{"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": true}, o).Expect(204)
	eqList(t, all(t, api.get("/v1/warehouses?isDefault=true", o).Expect(200), "id"), second)
	eqJSON(t, at(api.get("/v1/warehouses/"+first, o).Expect(200), "isDefault"), `false`)
	// The default cannot be unset nor deleted
	api.put("/v1/warehouses/"+second, M{"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": false}, o).Invalid("isDefault")
	api.delete("/v1/warehouses/"+second, o).Problem(409, "default_warehouse")
	api.delete("/v1/warehouses/"+first, o).Expect(204)
}

func TestRegistersNeedTheirPermissions(t *testing.T) {
	api := start(t)
	owner := api.signup("Loja A")
	seller := api.member(owner, "seller")
	api.get("/v1/units", seller).Expect(200)
	api.post("/v1/units", M{"code": "DZ", "description": "Dúzia"}, seller).Problem(403, "forbidden")
	api.get("/v1/units/trash", seller).Expect(403)
	api.get("/v1/units/"+uuidV7()+"/revisions", seller).Expect(403)
}
