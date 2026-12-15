package e2e_test

// Tracking of the stock by lot and serial number (04 §6.3): the lots of each document, where
// each lot is, and its path from the purchase to the customer

import (
	"testing"
)

func trackedProduct(api *API, session *Session, sku, tracking string) string {
	return api.create(session, "/v1/products", M{"sku": sku, "name": "Produto " + sku,
		"unitId": api.unitID(session, "UN"), "salePrice": "20", "costPrice": "5", "tracking": tracking})
}

func lotOf(t *testing.T, api *API, session *Session, product, code string) any {
	t.Helper()
	lots := api.get("/v1/stock/lots?productId="+product+"&code="+code, session).Expect(200)
	eq(t, size(t, lots), 1, code)
	return at(lots, "[0]")
}

func TestALotGoesFromThePurchaseToTheCustomer(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	from := defaultWarehouse(t, api, o)
	store := api.store(o)
	vitrine := api.create(o, "/v1/warehouses", M{"storeId": store, "code": "D02", "name": "Vitrine"})
	p := trackedProduct(api, o, "VAC", "lot")
	eq(t, s(t, api.get("/v1/products/"+p, o).Expect(200), "tracking"), "lot")
	plain := purchaseProduct(api, o, "PLAIN")
	sup := supplier(api, o)
	receipt := func(items A) M { return M{"supplierId": sup, "warehouseId": from, "items": items} }
	// The lots add to the quantity of the item; a product without tracking takes none
	api.post("/v1/purchase-receipts", receipt(A{M{"productId": p, "quantity": "10", "unitCost": "5",
		"lots": A{M{"code": "L1", "quantity": "6"}}}}), o).Invalid("items[0].lots")
	api.post("/v1/purchase-receipts", receipt(A{M{"productId": plain, "quantity": "1", "unitCost": "5",
		"lots": A{M{"code": "L1"}}}}), o).Invalid("items[0].lots")
	api.post("/v1/purchase-receipts", receipt(A{M{"productId": p, "quantity": "1", "unitCost": "5",
		"lots": A{M{"code": "L1", "expirationDate": "2027-13-01"}}}}), o).Invalid("items[0].lots[0].expirationDate")
	// A draft may lack them, the confirmation needs them
	missing := api.create(o, "/v1/purchase-receipts", receipt(A{M{"productId": p, "quantity": "2", "unitCost": "5"}}))
	api.action("/v1/purchase-receipts/"+missing+"/confirm", o).Invalid("items[0].lots")
	id := api.create(o, "/v1/purchase-receipts", receipt(A{M{"productId": p, "quantity": "10", "unitCost": "5",
		"lots": A{M{"code": " L1 ", "quantity": "6", "expirationDate": "2027-06-30", "manufacturingDate": "2026-12-01"},
			M{"code": "L2", "quantity": "4", "expirationDate": "2027-01-31"}}}}))
	draft := api.get("/v1/purchase-receipts/"+id, o).Expect(200)
	eq(t, s(t, draft, "items[0].lots[0].code"), "L1")
	eq(t, s(t, draft, "items[0].lots[0].quantity"), "6.0000")
	eq(t, s(t, draft, "items[0].lots[1].expirationDate"), "2027-01-31")
	api.action("/v1/purchase-receipts/"+id+"/confirm", o).Expect(200)

	// Where they are: the first to expire first
	lots := api.get("/v1/stock/lots?productId="+p, o).Expect(200)
	eqList(t, all(t, lots, "code"), "L2", "L1")
	eq(t, s(t, lots, "[1].quantity"), "6.0000")
	eq(t, s(t, lots, "[1].kind"), "lot")
	eq(t, s(t, lots, "[1].manufacturingDate"), "2026-12-01")
	eq(t, s(t, lots, "[1].balances[0].warehouseId"), from)
	eqJSON(t, at(lots, "[1].expired"), `false`)
	eq(t, size(t, api.get("/v1/stock/lots?expiresBefore=2027-02-01", o).Expect(200)), 1)
	eq(t, size(t, api.get("/v1/stock/lots?q=vac", o).Expect(200)), 2)
	l1 := s(t, lotOf(t, api, o, p, "L1"), "id")
	// The movement of the purchase says its lots
	purchase := api.get("/v1/stock/movements?sourceId="+id, o).Expect(200)
	eqList(t, all(t, at(purchase, "[0].lots"), "code"), "L1", "L2")

	// A transfer moves the lots it names
	transfer := api.create(o, "/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": vitrine,
		"items": A{M{"productId": p, "quantity": "2"}}})
	api.action("/v1/stock/transfers/"+transfer+"/complete", o).Invalid("items[0].lots")
	body := api.get("/v1/stock/transfers/"+transfer, o).Expect(200).(map[string]any)
	body["items"] = A{M{"productId": p, "quantity": "2", "lots": A{M{"code": "L1", "quantity": "2"}}}}
	api.put("/v1/stock/transfers/"+transfer, body, o).Expect(204)
	api.action("/v1/stock/transfers/"+transfer+"/complete", o).Expect(200)
	eq(t, size(t, api.get("/v1/stock/lots?warehouseId="+vitrine, o).Expect(200)), 1)

	// A sale takes the lots of its items, as much as each has
	openCash(api, o, "0")
	c := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Maria", "isCustomer": true})
	sale := func(lots A) M {
		body := saleBody(api, o, A{M{"productId": p, "quantity": "3", "lots": lots}})
		body["customerId"], body["complete"] = c, true
		body["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "60"}}
		return body
	}
	api.post("/v1/sales-orders", sale(A{}), o).Invalid("items[0].lots")
	api.post("/v1/sales-orders", sale(A{M{"code": "L2", "quantity": "3"}, M{"code": "X9", "quantity": "0"}}), o).
		Invalid("items[0].lots[1].quantity")
	api.post("/v1/sales-orders", sale(A{M{"code": "X9", "quantity": "3"}}), o).Invalid("items[0].lots[0].code")
	short := api.post("/v1/sales-orders", sale(A{M{"code": "L1", "quantity": "3"}}), o)
	// L1 has 4 in the first warehouse: 3 go, and 1 stays
	sold := s(t, short.Expect(201), "id")
	again := api.post("/v1/sales-orders", sale(A{M{"code": "L1", "quantity": "3"}}), o).Problem(409, "insufficient_stock")
	_, has := at(again, "errors").(map[string]any)["items[0].lots[0]"]
	truth(t, has, again)

	located := api.get("/v1/stock/lots/"+l1, o).Expect(200)
	eq(t, s(t, located, "quantity"), "3.0000")
	eqList(t, all(t, at(located, "balances"), "warehouseCode"), "D01", "D02")
	eqList(t, all(t, at(located, "balances"), "quantity"), "1.0000", "2.0000")

	// The path: from the supplier to the customer
	trace := api.get("/v1/stock/lots/"+l1+"/trace", o).Expect(200)
	eq(t, s(t, trace, "lot.code"), "L1")
	events := at(trace, "events")
	eqList(t, all(t, events, "reason"), "purchase", "transfer_out", "transfer_in", "sale")
	eqList(t, all(t, events, "quantity"), "6.0000", "2.0000", "2.0000", "3.0000")
	eq(t, s(t, events, "[0].partnerRole"), "supplier")
	eq(t, s(t, events, "[0].partnerName"), "Fornecedor")
	eq(t, s(t, events, "[0].documentCode"), "REC-000002")
	eq(t, s(t, events, "[1].documentCode"), "TRF-000001")
	eq(t, s(t, events, "[3].partnerRole"), "customer")
	eq(t, s(t, events, "[3].partnerId"), c)
	eq(t, s(t, events, "[3].partnerName"), "Maria")
	eq(t, s(t, events, "[3].sourceId"), sold)

	// A cancelled sale brings its lots back
	api.post("/v1/sales-orders/"+sold+"/cancel", M{"reason": "Devolução"}, o).Expect(200)
	eq(t, s(t, api.get("/v1/stock/lots/"+l1, o).Expect(200), "quantity"), "6.0000")
	eqList(t, all(t, at(api.get("/v1/stock/lots/"+l1+"/trace", o).Expect(200), "events"), "reason"),
		"purchase", "transfer_out", "transfer_in", "sale", "sale_return")
	// An expiration date is not changed by another entry
	api.post("/v1/stock/adjustments", M{"warehouseId": from, "reason": "adjustment", "items": A{M{"productId": p,
		"direction": "in", "quantity": "1", "lots": A{M{"code": "L1", "expirationDate": "2028-01-01"}}}}}, o).
		Invalid("items[0].lots[0].expirationDate")
	api.get("/v1/stock/lots/"+uuidV7(), o).Expect(404)
	api.get("/v1/stock/lots?kind=box", o).Expect(400)
}

func TestASerialNumberIsOneUnitInOnePlace(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	p := trackedProduct(api, o, "CEL", "serial")
	initial := func(quantity string, lots A) *Reply {
		return api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial",
			"items": A{M{"productId": p, "quantity": quantity, "unitCost": "500", "lots": lots}}}, o)
	}
	initial("2", A{M{"code": "SN1"}}).Invalid("items[0].lots")
	initial("2", A{M{"code": "SN1", "quantity": "2"}}).Invalid("items[0].lots[0].quantity")
	initial("2", A{M{"code": "SN1"}, M{"code": "SN2"}}).Expect(201)
	// A serial in stock does not enter again
	initial("1", A{M{"code": "SN1"}}).Invalid("items[0].lots[0].code")
	// A serial product sells no fraction, and keeps its tracking while it has stock
	body := api.get("/v1/products/"+p, o).Expect(200).(map[string]any)
	body["allowFraction"] = true
	api.put("/v1/products/"+p, body, o).Invalid("tracking")
	body["allowFraction"], body["tracking"] = false, "none"
	api.put("/v1/products/"+p, body, o).Invalid("tracking")
	service := api.create(o, "/v1/products", M{"sku": "SRV", "name": "Serviço", "kind": "service",
		"unitId": api.unitID(o, "UN"), "tracking": "serial"})
	eq(t, s(t, api.get("/v1/products/"+service, o).Expect(200), "tracking"), "none")
	api.post("/v1/products", M{"sku": "NS", "name": "Sem estoque", "unitId": api.unitID(o, "UN"),
		"controlsStock": false, "tracking": "lot"}, o).Invalid("tracking")
	// Counted by an adjustment with the serials, not by a count
	api.post("/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "selected",
		"items": A{M{"productId": p}}}, o).Invalid("items[0].productId")

	// The part of a service order leaves with its serial number
	c := customer(api, o)
	order := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{
		M{"productId": p, "quantity": "1", "lots": A{M{"code": "SN2"}}}}))
	moveTo(api, o, order, "in_progress", 200)
	act(api, o, order, "complete", M{"solution": "Troca do aparelho"}).Expect(200)
	sn2 := lotOf(t, api, o, p, "SN2")
	eq(t, s(t, sn2, "quantity"), "0.0000")
	eq(t, size(t, at(sn2, "balances")), 0)
	eq(t, size(t, api.get("/v1/stock/lots?inStock=true&productId="+p, o).Expect(200)), 1)
	trace := api.get("/v1/stock/lots/"+s(t, sn2, "id")+"/trace", o).Expect(200)
	eqList(t, all(t, at(trace, "events"), "reason"), "initial", "service_order")
	eq(t, s(t, trace, "events[1].documentCode"), "OS-000001")
	eq(t, s(t, trace, "events[1].partnerRole"), "customer")
	eq(t, s(t, trace, "events[1].partnerName"), "Carlos")
	eq(t, s(t, trace, "events[0].sourceType"), "manual")
	eqJSON(t, at(trace, "events[0].partnerRole"), `null`)

	// A manual entry is reversed with its serials
	moved := initial("1", A{M{"code": "SN3"}}).Expect(201)
	api.action("/v1/stock/movements/"+s(t, moved, "movements[0].id")+"/reverse", o).Expect(200)
	eq(t, s(t, lotOf(t, api, o, p, "SN3"), "quantity"), "0.0000")
	// Once out, a serial number may come back (a return, an exchange)
	initial("1", A{M{"code": "SN3"}}).Expect(201)
	eq(t, s(t, lotOf(t, api, o, p, "SN3"), "quantity"), "1.0000")
	// Another company sees nothing of them
	b := api.signup("Loja B")
	eq(t, size(t, api.get("/v1/stock/lots", b).Expect(200)), 0)
	api.get("/v1/stock/lots/"+s(t, sn2, "id")+"/trace", b).Expect(404)
}
