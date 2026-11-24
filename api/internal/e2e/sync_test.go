package e2e_test

// The sync of an offline client (the desktop, 12 §3, §4): GET /v1/sync/changes and what it sends
// back made offline (the client's ids, offlineAt, stockReview)

import (
	"net/url"
	"strconv"
	"testing"
	"time"

	"decisao/internal/core"
	"decisao/internal/syncer"
)

func init() {
	// What a test writes is answered at once
	syncer.Settle = 0
}

// changes follows the cursor until more is false: the changes of every page, and the cursor
func changes(api *API, session *Session, since string, limit int) ([]any, string) {
	api.t.Helper()
	var out []any
	for pages := 0; pages < 100; pages++ {
		path := "/v1/sync/changes?limit=" + strconv.Itoa(limit)
		if since != "" {
			path += "&since=" + url.QueryEscape(since)
		}
		page := api.get(path, session).Expect(200)
		out = append(out, arr(api.t, at(page, "changes"))...)
		since = s(api.t, page, "cursor")
		if at(page, "more") != true {
			return out, since
		}
	}
	api.t.Fatal("more after 100 pages")
	return nil, ""
}

// ofEntity: the ids of the changes of an entity, with their op
func ofEntity(t *testing.T, list []any, entity string) map[string]string {
	t.Helper()
	out := map[string]string{}
	for _, c := range list {
		if s(t, c, "entity") == entity {
			out[s(t, c, "id")] = s(t, c, "op")
		}
	}
	return out
}

func dataOf(t *testing.T, list []any, id string) any {
	t.Helper()
	for _, c := range list {
		if s(t, c, "id") == id {
			return at(c, "data")
		}
	}
	t.Fatalf("no change of %s", id)
	return nil
}

func TestTheSyncLoadsEverythingThenWhatChanged(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "19.90")
	brand := api.create(o, "/v1/brands", M{"name": "Marca X"})
	// The first load, in small pages: every page joined is the whole company
	first, cursor := changes(api, o, "", 3)
	all, _ := changes(api, o, "", 1000)
	eq(t, len(first), len(all))
	eq(t, ofEntity(t, all, "store")[api.store(o)], "upsert")
	eq(t, ofEntity(t, all, "product")[a], "upsert")
	eq(t, ofEntity(t, all, "brand")[brand], "upsert")
	truth(t, len(ofEntity(t, all, "payment_method")) > 0, "payment methods")
	truth(t, len(ofEntity(t, all, "warehouse")) == 1, "the warehouse")
	// Each row as its GET answers it
	eq(t, s(t, dataOf(t, all, a), "sku"), "A")
	eq(t, s(t, dataOf(t, all, a), "salePrice"), api.get("/v1/products/"+a, o).Expect(200).(map[string]any)["salePrice"].(string))
	balances := ofEntity(t, all, "stock_balance")
	eq(t, len(balances), 1)
	for id := range balances {
		eq(t, s(t, dataOf(t, all, id), "productId"), a)
		eq(t, s(t, dataOf(t, all, id), "available"), "10.0000")
	}
	// Nothing changed: nothing comes
	none, cursor := changes(api, o, cursor, 100)
	eq(t, len(none), 0)
	// A change, a delete and a sale: only those
	api.put("/v1/products/"+a, M{"sku": "A", "name": "Produto A novo", "unitId": api.unitID(o, "UN"), "salePrice": "21.00"}, o).Expect(204)
	api.delete("/v1/brands/"+brand, o).Expect(204)
	sale := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	next, cursor := changes(api, o, cursor, 100)
	eq(t, ofEntity(t, next, "product")[a], "upsert")
	eq(t, s(t, dataOf(t, next, a), "name"), "Produto A novo")
	eq(t, ofEntity(t, next, "brand")[brand], "delete")
	eq(t, ofEntity(t, next, "sales_order")[sale], "upsert")
	_, hasData := obj(t, next[len(next)-1])["data"]
	truth(t, !hasData, "a delete has no data")
	// Only the items of a sale changed: the sale comes again
	api.put("/v1/sales-orders/"+sale, saleBody(api, o, A{M{"productId": a, "quantity": "3"}}), o).Expect(204)
	items, cursor := changes(api, o, cursor, 100)
	eq(t, ofEntity(t, items, "sales_order")[sale], "upsert")
	eq(t, s(t, dataOf(t, items, sale), "items[0].quantity"), "3.0000")
	// A product deleted and restored is there: not a delete
	gone := api.create(o, "/v1/products", M{"sku": "G", "name": "Volta", "unitId": api.unitID(o, "UN"), "salePrice": "1"})
	_, cursor = changes(api, o, cursor, 100)
	api.delete("/v1/products/"+gone, o).Expect(204)
	api.action("/v1/products/"+gone+"/restore", o).Expect(200)
	back, _ := changes(api, o, cursor, 100)
	eq(t, ofEntity(t, back, "product")[gone], "upsert")
}

func TestTheSyncShowsOnlyWhatTheUserSees(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	other := api.signup("Loja B")
	seller := api.member(o, "seller")
	a := stocked(api, o, "A", "10")
	hidden := stocked(api, other, "B", "10")
	mine := api.create(seller, "/v1/sales-orders", saleBody(api, seller, A{M{"productId": a, "quantity": "1"}}))
	owners := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	supplier := api.create(o, "/v1/partners", M{"personType": "company", "name": "Fornecedor", "isSupplier": true, "isCustomer": false})
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Cliente", "isCustomer": true})
	list, sellerCursor := changes(api, seller, "", 1000)
	// Without sales.view_all, their own sales; the other company's nothing
	sales := ofEntity(t, list, "sales_order")
	eq(t, sales[mine], "upsert")
	_, seen := sales[owners]
	truth(t, !seen, "the owner's sale")
	_, seen = ofEntity(t, list, "product")[hidden]
	truth(t, !seen, "another company's product")
	// The customers only
	eq(t, ofEntity(t, list, "partner")[customer], "upsert")
	_, seen = ofEntity(t, list, "partner")[supplier]
	truth(t, !seen, "a supplier")
	// Without products.view_cost, no costs
	truth(t, at(dataOf(t, list, a), "costPrice") == nil, "the cost")
	// The owner sees more: a cursor of another scope starts over
	owner := api.get("/v1/sync/changes?limit=1", o).Expect(200)
	truth(t, s(t, owner, "scope") != s(t, api.get("/v1/sync/changes?limit=1", seller).Expect(200), "scope"), "the scopes")
	api.get("/v1/sync/changes?since="+url.QueryEscape(sellerCursor), o).Problem(410, "sync_reset")
	api.get("/v1/sync/changes?since=nada", o).Invalid("since")
	api.get("/v1/sync/changes?limit=1001", o).Invalid("limit")
	api.get("/v1/sync/changes", nil).Problem(401, "unauthorized")
}

func TestAnOfflineSaleIsKeptOnceAndMayTakeMoreThanTheStock(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "10")
	openCash(api, o, "0")
	id := core.NewID().String()
	yesterday := time.Now().Add(-26 * time.Hour).UTC()
	body := saleBody(api, o, A{M{"productId": a, "quantity": "12"}})
	body["id"], body["channel"], body["complete"] = id, "desktop", true
	body["offlineAt"] = yesterday.Format(time.RFC3339)
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "120.00"}}
	// Online, 12 of 10 is refused; offline it goes in, to be checked
	online := saleBody(api, o, A{M{"productId": a, "quantity": "12"}})
	online["complete"], online["payments"] = true, body["payments"]
	api.post("/v1/sales-orders", online, o).Problem(409, "insufficient_stock")
	sale := api.post("/v1/sales-orders", body, o).Expect(201)
	eq(t, s(t, sale, "id"), id)
	eq(t, s(t, sale, "status"), "completed")
	eq(t, s(t, sale, "channel"), "desktop")
	eq(t, at(sale, "stockReview"), any(true))
	eq(t, s(t, sale, "issueDate"), core.LocalDate(yesterday).Format("2006-01-02"))
	eq(t, available(api, o, a), "-2.0000")
	// Sent again (the answer was lost): the same sale, nothing taken twice
	again := api.post("/v1/sales-orders", body, o).Expect(200)
	eq(t, s(t, again, "code"), s(t, sale, "code"))
	eq(t, available(api, o, a), "-2.0000")
	eq(t, count(t, o.CompanyID, "select count(*) from sales_order where tenant_id = @tenant"), int64(1))
	// The filter of the ones to check
	eqList(t, all(t, api.get("/v1/sales-orders?stockReview=true", o).Expect(200), "id"), id)
	// The bell counts it until someone checks the stock (the review); again, the same sale
	eq(t, s(t, api.get("/v1/dashboard/summary", o).Expect(200), "salesToReview"), "1")
	reviewed := api.post("/v1/sales-orders/"+id+"/review", nil, o).Expect(200)
	eq(t, at(reviewed, "stockReview"), any(false))
	eq(t, s(t, reviewed, "status"), "completed")
	eq(t, s(t, api.get("/v1/dashboard/summary", o).Expect(200), "salesToReview"), "0")
	eqList(t, all(t, api.get("/v1/sales-orders?stockReview=true", o).Expect(200), "id"))
	api.post("/v1/sales-orders/"+id+"/review", nil, o).Expect(200)
	// Within the stock, nothing to check; a clock ahead is taken as now
	b := saleBody(api, o, A{M{"productId": stocked(api, o, "B", "5"), "quantity": "1"}})
	b["id"], b["complete"] = core.NewID().String(), true
	b["offlineAt"] = time.Now().Add(48 * time.Hour).UTC().Format(time.RFC3339)
	b["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "5.00"}}
	ahead := api.post("/v1/sales-orders", b, o).Expect(201)
	eq(t, at(ahead, "stockReview"), any(false))
	at2, _ := time.Parse(time.RFC3339Nano, s(t, ahead, "offlineAt"))
	truth(t, !at2.After(time.Now()), "offlineAt ahead of now")
	// Not offline: not taken, and never set by a PUT
	draft := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	put := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	put["offlineAt"] = yesterday.Format(time.RFC3339)
	api.put("/v1/sales-orders/"+draft, put, o).Expect(204)
	truth(t, at(api.get("/v1/sales-orders/"+draft, o).Expect(200), "offlineAt") == nil, "offlineAt by a PUT")
}

func TestAnOfflineServiceOrderAndCustomerAreKeptOnce(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	customer := core.NewID().String()
	// The bodies as the desktop sends them (userviceorder.pas)
	partner := M{"id": customer, "personType": "individual", "name": "Cliente do balcão", "document": nil,
		"mobile": "(11) 98888-7777", "isCustomer": true}
	eq(t, s(t, api.post("/v1/partners", partner, o).Expect(201), "id"), customer)
	eq(t, s(t, api.post("/v1/partners", partner, o).Expect(200), "name"), "Cliente do balcão")
	order := core.NewID().String()
	opened := time.Now().Add(-3 * time.Hour).UTC().Truncate(time.Second)
	body := M{"id": order, "storeId": api.store(o), "customerId": customer, "reportedIssue": "Não liga",
		"priority": "urgent", "contactPhone": "(11) 98888-7777", "promisedAt": time.Now().Add(72 * time.Hour).UTC().Format(time.RFC3339),
		"equipments": []M{{"equipmentType": "Celular", "brand": "Motorola", "model": "G8", "serialNumber": nil,
			"imei": "359876543210987", "accessories": "Capa", "condition": nil}},
		"offlineAt": opened.Format(time.RFC3339)}
	first := api.post("/v1/service-orders", body, o).Expect(201)
	openedAt, _ := time.Parse(time.RFC3339Nano, s(t, first, "openedAt"))
	truth(t, openedAt.Equal(opened), "openedAt", openedAt, opened)
	eq(t, s(t, first, "priority"), "urgent")
	eq(t, len(arr(t, at(first, "equipments"))), 1)
	eq(t, s(t, api.post("/v1/service-orders", body, o).Expect(200), "code"), s(t, first, "code"))
	eq(t, count(t, o.CompanyID, "select count(*) from service_order where tenant_id = @tenant"), int64(1))
}
