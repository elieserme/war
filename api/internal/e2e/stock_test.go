package e2e_test

// Warehouses, balances, movements, adjustments, transfers and inventory counts (04 §6, §11.2)

import (
	"net/http"
	"sort"
	"strings"
	"sync"
	"testing"
	"time"
)

func stockProduct(api *API, session *Session, sku string) string {
	return api.create(session, "/v1/products", M{"sku": sku, "name": "Produto " + sku,
		"unitId": api.unitID(session, "UN"), "salePrice": "20", "costPrice": "5", "minStock": "3"})
}

func defaultWarehouse(t *testing.T, api *API, session *Session) string {
	t.Helper()
	warehouses := api.get("/v1/warehouses?isDefault=true", session).Expect(200)
	eq(t, size(t, warehouses), 1)
	return s(t, warehouses, "[0].id")
}

func adjust(api *API, session *Session, warehouse, reason string, item M) any {
	api.t.Helper()
	return api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": reason, "items": A{item}}, session).Expect(201)
}

func balance(api *API, session *Session, query string) any {
	api.t.Helper()
	return api.get("/v1/stock/balances?"+query, session).Expect(200)
}

func TestANewStoreGetsItsDefaultWarehouse(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	store := api.create(o, "/v1/stores", M{"name": "Filial"})
	warehouses := api.get("/v1/warehouses?storeId="+store, o).Expect(200)
	eqList(t, all(t, warehouses, "code"), "D02")
	eqJSON(t, at(warehouses, "[0].isDefault"), `true`)
	warehouse := s(t, warehouses, "[0].id")
	// The default is changed by setting another one, and is not deleted
	other := api.create(o, "/v1/warehouses", M{"storeId": store, "code": "d03", "name": "Fundos", "isDefault": true})
	eqJSON(t, at(api.get("/v1/warehouses/"+warehouse, o).Expect(200), "isDefault"), `false`)
	created := api.get("/v1/warehouses/"+other, o).Expect(200)
	eq(t, s(t, created, "code"), "D03")
	eqJSON(t, at(created, "isDefault"), `true`)
	api.delete("/v1/warehouses/"+other, o).Problem(409, "default_warehouse")
	// A warehouse with stock is not deleted
	p := stockProduct(api, o, "P1")
	adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "2"})
	api.delete("/v1/warehouses/"+warehouse, o).Problem(409, "warehouse_not_empty")
}

func TestEntriesKeepTheWeightedAverageCost(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	p := stockProduct(api, o, "P1")
	adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "10", "unitCost": "4"})
	adjust(api, o, warehouse, "adjustment", M{"productId": p, "direction": "in", "quantity": "30", "unitCost": "8"})
	// (10 × 4 + 30 × 8) / 40 = 7
	balances := balance(api, o, "productId="+p)
	eq(t, s(t, balances, "[0].quantity"), "40.0000")
	eq(t, s(t, balances, "[0].averageCost"), "7.0000")
	eq(t, s(t, api.get("/v1/products/"+p, o).Expect(200), "averageCost"), "7.0000")
	// Exits take the average cost and keep it
	adjust(api, o, warehouse, "loss", M{"productId": p, "quantity": "5"})
	reply := api.get("/v1/products/"+p+"/movements", o)
	eq(t, reply.Header.Get("X-Total-Count"), "3")
	movements := reply.Expect(200)
	eq(t, s(t, movements, "[0].reason"), "loss")
	eq(t, s(t, movements, "[0].direction"), "out")
	eq(t, s(t, movements, "[0].unitCost"), "7.0000")
	eq(t, s(t, movements, "[0].totalCost"), "35.00")
	eq(t, s(t, movements, "[0].balanceAfter"), "35.0000")
	eq(t, s(t, movements, "[0].averageCostAfter"), "7.0000")
	eq(t, s(t, movements, "[0].sku"), "P1")
	// newQuantity moves the difference
	adjust(api, o, warehouse, "adjustment", M{"productId": p, "newQuantity": "32"})
	stock := api.get("/v1/products/"+p+"/stock", o).Expect(200)
	eq(t, s(t, stock, "[0].quantity"), "32.0000")
	eq(t, s(t, stock, "[0].available"), "32.0000")
	eq(t, s(t, stock, "[0].warehouseCode"), "D01")
	// The averageCost of the product is in its history
	types := all(t, api.get("/v1/products/"+p+"/revisions", o).Expect(200), "type")
	eqList(t, types[:2], "create", "update")
	api.get("/v1/products/"+uuidV7()+"/stock", o).Problem(404, "not_found")
	api.get("/v1/stock/movements?dateFrom=ontem", o).Problem(400, "bad_request")
	today := time.Now().UTC().Format("2006-01-02")
	eq(t, size(t, api.get("/v1/stock/movements?productId="+p+"&dateFrom=2020-01-01&dateTo="+today, o).Expect(200)), 4)
}

func TestAnExitNeedsStock(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	p := stockProduct(api, o, "P1")
	adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "2"})
	problem := api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "loss",
		"items": A{M{"productId": p, "quantity": "3"}}}, o).Problem(409, "insufficient_stock")
	eqJSON(t, at(problem, "errors").(map[string]any)["items[0]"], `["P1: disponível 2, necessário 3."]`)
	// loss only goes out
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "loss",
		"items": A{M{"productId": p, "direction": "in", "quantity": "1"}}}, o).Invalid("items[0].direction")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "adjustment", "items": A{M{"productId": p}}}, o).Invalid("items[0]")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "sale", "items": A{}}, o).Expect(422)
	api.post("/v1/stock/adjustments", M{"warehouseId": uuidV7(), "reason": "initial",
		"items": A{M{"productId": p, "quantity": "1"}}}, o).Invalid("warehouseId")
	eq(t, s(t, balance(api, o, "productId="+p), "[0].quantity"), "2.0000")
}

func TestConcurrentExitsNeverTakeTheBalanceBelowZero(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	p := stockProduct(api, o, "P1")
	adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "10"})
	body := jsonOf(M{"warehouseId": warehouse, "reason": "internal_use", "items": A{M{"productId": p, "quantity": "1"}}})
	statuses := make([]int, 20)
	var wg sync.WaitGroup
	for i := range statuses {
		wg.Go(func() {
			request, _ := http.NewRequest("POST", api.base+"/v1/stock/adjustments", strings.NewReader(body))
			request.Header.Set("Authorization", "Bearer "+o.Access)
			request.Header.Set("Content-Type", "application/json")
			response, err := api.http.Do(request)
			if err != nil {
				return
			}
			response.Body.Close()
			statuses[i] = response.StatusCode
		})
	}
	wg.Wait()
	created, refused := 0, 0
	for _, status := range statuses {
		switch status {
		case 201:
			created++
		case 409:
			refused++
		}
	}
	truth(t, created == 10 && refused == 10, statuses)
	eq(t, s(t, balance(api, o, "productId="+p), "[0].quantity"), "0.0000")
}

func TestAManualMovementIsReversedOnce(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	p := stockProduct(api, o, "P1")
	adjustment := adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "4", "unitCost": "2"})
	eq(t, size(t, at(adjustment, "movements")), 1)
	eq(t, s(t, adjustment, "movements[0].sourceId"), s(t, adjustment, "id"))
	movement := s(t, adjustment, "movements[0].id")
	reversal := api.action("/v1/stock/movements/"+movement+"/reverse", o).Expect(200)
	eq(t, s(t, reversal, "reason"), "reversal")
	eq(t, s(t, reversal, "direction"), "out")
	eq(t, s(t, reversal, "reversalOf"), movement)
	api.action("/v1/stock/movements/"+movement+"/reverse", o).Problem(409, "already_reversed")
	api.action("/v1/stock/movements/"+s(t, reversal, "id")+"/reverse", o).Problem(409, "not_reversible")
	api.action("/v1/stock/movements/"+uuidV7()+"/reverse", o).Problem(404, "not_found")
	eq(t, s(t, balance(api, o, "productId="+p), "[0].quantity"), "0.0000")
}

func TestLowStockComparesToTheMinimum(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	low, ok, none := stockProduct(api, o, "P1"), stockProduct(api, o, "P2"), stockProduct(api, o, "P3")
	adjust(api, o, warehouse, "initial", M{"productId": low, "quantity": "2"})
	adjust(api, o, warehouse, "initial", M{"productId": ok, "quantity": "5"})
	lows := all(t, api.get("/v1/products?lowStock=true", o).Expect(200), "id")
	sort.Strings(lows)
	expected := []string{low, none}
	sort.Strings(expected)
	eqList(t, lows, expected...)
	store := s(t, api.get("/v1/stores", o).Expect(200), "[0].id")
	other := api.create(o, "/v1/stores", M{"name": "Filial"})
	eq(t, size(t, api.get("/v1/products?lowStock=true&storeId="+store, o).Expect(200)), 2)
	eq(t, size(t, api.get("/v1/products?lowStock=true&storeId="+other, o).Expect(200)), 3)
	eqList(t, all(t, balance(api, o, "belowMin=true"), "productId"), low)
	eqList(t, all(t, balance(api, o, "q=p2"), "productId"), ok)
	eqList(t, all(t, balance(api, o, "storeId="+other), "productId"))
}

func TestTheCostOfTheStockIsOnlyForWhoMaySeeIt(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sl := api.member(o, "seller")
	warehouse := defaultWarehouse(t, api, o)
	p := stockProduct(api, o, "P1")
	adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "2", "unitCost": "3"})
	balances := api.get("/v1/stock/balances", sl).Expect(200)
	eq(t, s(t, balances, "[0].quantity"), "2.0000")
	truth(t, at(balances, "[0].averageCost") == nil, jsonOf(balances))
	movements := api.get("/v1/stock/movements", sl).Expect(200)
	truth(t, at(movements, "[0].unitCost") == nil && at(movements, "[0].totalCost") == nil, jsonOf(movements))
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial", "items": A{M{"productId": p, "quantity": "1"}}}, sl).Expect(403)
	api.get("/v1/stock/transfers", sl).Expect(403)
	api.get("/v1/inventory-counts", sl).Expect(403)
}

func TestATransferMovesTheStockAtTheOriginCost(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	from := defaultWarehouse(t, api, o)
	store := s(t, api.get("/v1/stores", o).Expect(200), "[0].id")
	to := api.create(o, "/v1/warehouses", M{"storeId": store, "code": "D02", "name": "Vitrine"})
	p := stockProduct(api, o, "P1")
	adjust(api, o, from, "initial", M{"productId": p, "quantity": "10", "unitCost": "6"})
	transfer := api.create(o, "/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": to, "items": A{M{"productId": p, "quantity": "4"}}})
	draft := api.get("/v1/stock/transfers/"+transfer, o).Expect(200).(map[string]any)
	eq(t, s(t, draft, "code"), "TRF-000001")
	eq(t, s(t, draft, "status"), "draft")
	eq(t, s(t, draft, "items[0].quantity"), "4.0000")
	// The API keeps the number and the status
	draft["status"], draft["code"], draft["notes"] = "completed", "X", "Vitrine nova"
	api.put("/v1/stock/transfers/"+transfer, draft, o).Expect(204)
	kept := api.get("/v1/stock/transfers/"+transfer, o).Expect(200)
	eq(t, s(t, kept, "code")+" "+s(t, kept, "status"), "TRF-000001 draft")
	done := api.action("/v1/stock/transfers/"+transfer+"/complete", o).Expect(200)
	eq(t, s(t, done, "status"), "completed")
	_, isText := at(done, "completedAt").(string)
	truth(t, isText, "completedAt")
	target := balance(api, o, "productId="+p+"&warehouseId="+to)
	eq(t, s(t, target, "[0].quantity"), "4.0000")
	eq(t, s(t, target, "[0].averageCost"), "6.0000")
	eq(t, s(t, balance(api, o, "productId="+p+"&warehouseId="+from), "[0].quantity"), "6.0000")
	reasons := all(t, api.get("/v1/stock/movements?sourceId="+transfer, o).Expect(200), "reason")
	sort.Strings(reasons)
	eqList(t, reasons, "transfer_in", "transfer_out")
	// Done is done
	api.action("/v1/stock/transfers/"+transfer+"/cancel", o).Problem(409, "invalid_status")
	api.action("/v1/stock/transfers/"+transfer+"/complete", o).Problem(409, "invalid_status")
	api.delete("/v1/stock/transfers/"+transfer, o).Problem(409, "invalid_status")
	api.post("/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": from, "items": A{M{"productId": p, "quantity": "1"}}}, o).Invalid("toWarehouseId")
	api.post("/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": to, "items": A{}}, o).Invalid("items")
	api.post("/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": to, "items": A{
		M{"productId": p, "quantity": "1"}, M{"productId": p, "quantity": "2"}}}, o).Invalid("items[1].productId")
	// More than the origin has
	second := api.create(o, "/v1/stock/transfers", M{"fromWarehouseId": from, "toWarehouseId": to, "items": A{M{"productId": p, "quantity": "7"}}})
	eq(t, s(t, api.get("/v1/stock/transfers/"+second, o).Expect(200), "code"), "TRF-000002")
	api.action("/v1/stock/transfers/"+second+"/complete", o).Problem(409, "insufficient_stock")
	eq(t, s(t, api.action("/v1/stock/transfers/"+second+"/cancel", o).Expect(200), "status"), "cancelled")
}

func TestAnInventoryCountAdjustsTheDifferences(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	more, less, same := stockProduct(api, o, "P1"), stockProduct(api, o, "P2"), stockProduct(api, o, "P3")
	for _, p := range []string{more, less, same} {
		adjust(api, o, warehouse, "initial", M{"productId": p, "quantity": "5"})
	}
	count := api.create(o, "/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "full"})
	open := api.get("/v1/inventory-counts/"+count, o).Expect(200)
	eq(t, s(t, open, "code")+" "+s(t, open, "status"), "INV-000001 open")
	started := api.action("/v1/inventory-counts/"+count+"/start", o).Expect(200)
	eq(t, s(t, started, "status"), "counting")
	eq(t, size(t, at(started, "items")), 3)
	eq(t, s(t, find(t, at(started, "items"), "productId", more), "expectedQuantity"), "5.0000")
	truth(t, at(find(t, at(started, "items"), "productId", more), "difference") == nil, "no difference yet")
	counted := api.put("/v1/inventory-counts/"+count+"/items", M{"items": A{
		M{"productId": more, "countedQuantity": "7"},
		M{"productId": less, "countedQuantity": "1"},
		M{"productId": same, "countedQuantity": "5"},
	}}, o).Expect(200)
	eq(t, s(t, find(t, at(counted, "items"), "productId", less), "difference"), "-4.0000")
	eq(t, s(t, find(t, at(counted, "items"), "productId", less), "countedBy"), o.UserID)
	// Counted is not changed by a PUT of the count
	api.put("/v1/inventory-counts/"+count, M{"warehouseId": warehouse}, o).Problem(409, "invalid_status")
	eq(t, s(t, api.action("/v1/inventory-counts/"+count+"/close", o).Expect(200), "status"), "closed")
	eq(t, s(t, balance(api, o, "productId="+more), "[0].quantity"), "7.0000")
	eq(t, s(t, balance(api, o, "productId="+less), "[0].quantity"), "1.0000")
	eqList(t, all(t, api.get("/v1/stock/movements?sourceId="+count, o).Expect(200), "reason"), "inventory", "inventory")
	api.action("/v1/inventory-counts/"+count+"/cancel", o).Problem(409, "invalid_status")
}

func TestAnInventoryCountTakesItsProducts(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	warehouse := defaultWarehouse(t, api, o)
	parts := api.create(o, "/v1/product-categories", M{"name": "Peças"})
	filters := api.create(o, "/v1/product-categories", M{"name": "Filtros", "parentId": parts})
	inside := stockProduct(api, o, "P1")
	body := api.get("/v1/products/"+inside, o).Expect(200).(map[string]any)
	body["categoryId"] = filters
	api.put("/v1/products/"+inside, body, o).Expect(204)
	outside := stockProduct(api, o, "P2")
	api.post("/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "category"}, o).Invalid("categoryId")
	api.post("/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "selected"}, o).Invalid("items")
	api.post("/v1/inventory-counts", M{"warehouseId": warehouse, "items": A{M{"productId": inside}}}, o).Invalid("items")
	byCategory := api.create(o, "/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "category", "categoryId": parts})
	started := api.action("/v1/inventory-counts/"+byCategory+"/start", o).Expect(200)
	eqList(t, all(t, at(started, "items"), "productId"), inside)
	eq(t, s(t, started, "items[0].expectedQuantity"), "0.0000")
	// A product found on the shelf joins the count
	counted := api.put("/v1/inventory-counts/"+byCategory+"/items", M{"items": A{M{"productId": outside, "countedQuantity": "2"}}}, o).Expect(200)
	eq(t, size(t, at(counted, "items")), 2)
	api.action("/v1/inventory-counts/"+byCategory+"/close", o).Expect(200)
	eq(t, s(t, balance(api, o, "productId="+outside), "[0].quantity"), "2.0000")
	selected := api.create(o, "/v1/inventory-counts", M{"warehouseId": warehouse, "scope": "selected", "items": A{M{"productId": outside}}})
	started = api.action("/v1/inventory-counts/"+selected+"/start", o).Expect(200)
	eq(t, s(t, started, "items[0].expectedQuantity"), "2.0000")
	api.put("/v1/inventory-counts/"+selected+"/items", M{"items": A{}}, o).Invalid("items")
	eq(t, s(t, api.action("/v1/inventory-counts/"+selected+"/cancel", o).Expect(200), "status"), "cancelled")
	api.delete("/v1/inventory-counts/"+selected, o).Problem(409, "invalid_status")
}
