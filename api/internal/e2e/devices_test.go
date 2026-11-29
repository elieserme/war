package e2e_test

// The mobile offline (13 §3): the devices, the profile mobile of the sync, the sale made
// offline that arrives after its cash session closed, and the permissions of the offline

import (
	"net/url"
	"testing"
	"time"

	"decisao/internal/core"
)

func device(platform string, pending int) M {
	return M{"platform": platform, "name": "Celular", "appVersion": "1.0.0", "pending": pending}
}

func TestADeviceRegistersOnceAndCanBeRevoked(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	other := api.signup("Loja B")
	phone := core.NewID().String()
	// The first time, 201 and the number of the company; then the same number
	first := api.put("/v1/sync/devices/"+phone, device("android", 0), seller).Expect(201)
	eq(t, s(t, first, "number"), "1")
	eq(t, s(t, first, "userId"), seller.UserID)
	eq(t, at(first, "hasPushToken"), any(false))
	body := device("android", 3)
	body["pushToken"] = "ExponentPushToken[abc]"
	again := api.put("/v1/sync/devices/"+phone, body, seller).Expect(200)
	eq(t, s(t, again, "number"), "1")
	eq(t, s(t, again, "pending"), "3")
	eq(t, at(again, "hasPushToken"), any(true))
	// The token is kept when not sent, and "" clears it
	eq(t, at(api.put("/v1/sync/devices/"+phone, device("android", 3), seller).Expect(200), "hasPushToken"), any(true))
	clear := device("android", 3)
	clear["pushToken"] = ""
	eq(t, at(api.put("/v1/sync/devices/"+phone, clear, seller).Expect(200), "hasPushToken"), any(false))
	tablet := core.NewID().String()
	eq(t, s(t, api.put("/v1/sync/devices/"+tablet, device("ios", 0), o).Expect(201), "number"), "2")
	// The same id in another company is another device; by another user, a conflict
	eq(t, s(t, api.put("/v1/sync/devices/"+phone, device("ios", 0), other).Expect(201), "number"), "1")
	api.put("/v1/sync/devices/"+phone, device("android", 0), o).Problem(409, "device_conflict")
	api.put("/v1/sync/devices/"+phone, device("blackberry", 0), seller).Invalid("platform")
	api.put("/v1/sync/devices/"+phone, M{"platform": "android", "pending": -1}, seller).Invalid("pending")
	api.put("/v1/sync/devices/"+phone, device("android", 0), nil).Problem(401, "unauthorized")
	// Their own; another's with users.read
	eqList(t, all(t, api.get("/v1/sync/devices", seller).Expect(200), "id"), phone)
	api.get("/v1/sync/devices?userId="+o.UserID, seller).Problem(403, "forbidden")
	eqList(t, all(t, api.get("/v1/sync/devices?userId="+seller.UserID, o).Expect(200), "id"), phone)
	eq(t, s(t, api.get("/v1/sync/devices/"+phone, o).Expect(200), "number"), "1")
	api.get("/v1/sync/devices/"+tablet, seller).Problem(404, "not_found")
	// The sync names its device: another user's is refused
	api.get("/v1/sync/changes?limit=1&deviceId="+phone, seller).Expect(200)
	api.get("/v1/sync/changes?limit=1&deviceId="+phone, o).Problem(409, "device_conflict")
	api.get("/v1/sync/changes?limit=1&deviceId=nada", seller).Invalid("deviceId")
	// Revoked by who edits the users: the device is refused from then on, and stays listed
	api.delete("/v1/sync/devices/"+tablet, seller).Problem(404, "not_found")
	api.delete("/v1/sync/devices/"+phone, o).Expect(204)
	api.delete("/v1/sync/devices/"+phone, seller).Expect(204)
	api.put("/v1/sync/devices/"+phone, device("android", 0), seller).Problem(401, "device_revoked")
	api.get("/v1/sync/changes?limit=1&deviceId="+phone, seller).Problem(401, "device_revoked")
	api.get("/v1/sync/events?deviceId="+phone, seller).Problem(401, "device_revoked")
	truth(t, at(api.get("/v1/sync/devices", seller).Expect(200), "[0].revokedAt") != nil, "revokedAt")
	// Without a device, the sync is as before (the desktop)
	api.get("/v1/sync/changes?limit=1", seller).Expect(200)
	// Their own, revoked by themselves
	api.delete("/v1/sync/devices/"+tablet, o).Expect(204)
	api.delete("/v1/sync/devices/"+core.NewID().String(), o).Problem(404, "not_found")
}

func TestTheMobileProfileKeepsLess(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	a := stocked(api, o, "A", "10")
	mine := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	old := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	exec(t, o.CompanyID, "update sales_order set issue_date = current_date - 40 where tenant_id = @tenant and id = $1", old)
	theirs := api.create(seller, "/v1/sales-orders", saleBody(api, seller, A{M{"productId": a, "quantity": "1"}}))
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Cliente", "isCustomer": true})
	order := func(session *Session) string {
		return api.create(session, "/v1/service-orders", M{"storeId": api.store(session), "customerId": customer,
			"reportedIssue": "Não liga", "equipments": []M{{"equipmentType": "Celular"}}})
	}
	ownOrder, theirOrder := order(o), order(seller)
	closed := openCash(api, o, "0")
	api.post("/v1/cash-sessions/"+closed+"/close", M{"closingAmountDeclared": "0"}, o).Expect(200)
	open := openCash(api, o, "0")
	// The desktop: every sale of the 90 days (sales.view_all), every order, the sessions
	desktop, desktopCursor := changes(api, o, "", 1000)
	for _, id := range []string{mine, old, theirs} {
		eq(t, ofEntity(t, desktop, "sales_order")[id], "upsert", id)
	}
	eq(t, len(ofEntity(t, desktop, "service_order")), 2)
	eq(t, len(ofEntity(t, desktop, "cash_session")), 2)
	// The mobile: their own sales of the 30 days, their orders, the open session
	list := mobileChanges(api, o)
	sales := ofEntity(t, list, "sales_order")
	eq(t, len(sales), 1)
	eq(t, sales[mine], "upsert")
	orders := ofEntity(t, list, "service_order")
	eq(t, len(orders), 1)
	eq(t, orders[ownOrder], "upsert")
	_, seen := orders[theirOrder]
	truth(t, !seen, "another's order")
	sessions := ofEntity(t, list, "cash_session")
	eq(t, len(sessions), 1)
	eq(t, sessions[open], "upsert")
	// Another profile is another scope
	mobile := api.get("/v1/sync/changes?limit=1&profile=mobile", o).Expect(200)
	truth(t, s(t, mobile, "scope") != s(t, api.get("/v1/sync/changes?limit=1", o).Expect(200), "scope"), "the scopes")
	api.get("/v1/sync/changes?profile=mobile&since="+url.QueryEscape(desktopCursor), o).Problem(410, "sync_reset")
	api.get("/v1/sync/changes?profile=celular", o).Invalid("profile")
	eq(t, s(t, api.get("/v1/sync/changes?limit=1&profile=desktop", o).Expect(200), "scope"),
		s(t, api.get("/v1/sync/changes?limit=1", o).Expect(200), "scope"))
}

func mobileChanges(api *API, session *Session) []any {
	api.t.Helper()
	var out []any
	since := ""
	for pages := 0; pages < 100; pages++ {
		page := api.get("/v1/sync/changes?profile=mobile&limit=1000&since="+url.QueryEscape(since), session).Expect(200)
		out = append(out, arr(api.t, at(page, "changes"))...)
		since = s(api.t, page, "cursor")
		if at(page, "more") != true {
			return out
		}
	}
	api.t.Fatal("more after 100 pages")
	return nil
}

func balanceOf(api *API, session *Session, account string) string {
	return s(api.t, api.get("/v1/financial-accounts/"+account, session).Expect(200), "currentBalance")
}

func TestAnOfflineSaleJoinsTheSessionOpenWhenItWasMade(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "50")
	account := cashAccount(api, o)
	cash := methodID(api, o, "cash")
	session := openCash(api, o, "0")
	// The session was opened two hours ago; a sale of 50.00 was made on a phone an hour ago
	exec(t, o.CompanyID, "update cash_session set opened_at = now() - interval '2 hours' where tenant_id = @tenant and id = $1", session)
	madeAt := time.Now().Add(-time.Hour).UTC()
	offline := func(at time.Time, amount string) M {
		body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
		body["id"], body["channel"], body["complete"] = core.NewID().String(), "mobile", true
		body["offlineAt"] = at.Format(time.RFC3339)
		body["payments"] = A{M{"paymentMethodId": cash, "amount": amount}}
		return body
	}
	// The phone still has it in its queue: the closing warns
	phone := core.NewID().String()
	api.put("/v1/sync/devices/"+phone, device("android", 1), o).Expect(201)
	summary := api.get("/v1/cash-sessions/"+session+"/summary", o).Expect(200)
	eq(t, s(t, summary, "pendingDevices[0].id"), phone)
	eq(t, s(t, summary, "pendingDevices[0].pending"), "1")
	// Counted with the money of the sale: a surplus of 50.00
	closed := api.post("/v1/cash-sessions/"+session+"/close", M{"closingAmountDeclared": "50.00"}, o).Expect(200)
	eq(t, s(t, closed, "difference"), "50.00")
	eq(t, balanceOf(api, o, account), "50.00")
	// It arrives: it joins the closed session, which explains the surplus
	sale := api.post("/v1/sales-orders", offline(madeAt, "50.00"), o).Expect(201)
	eq(t, s(t, sale, "cashSessionId"), session)
	eq(t, at(sale, "lateEntry"), any(true))
	eq(t, s(t, sale, "status"), "completed")
	late := api.get("/v1/cash-sessions/"+session, o).Expect(200)
	eq(t, s(t, late, "status"), "closed")
	eq(t, s(t, late, "closingAmountExpected"), "50.00")
	eq(t, s(t, late, "difference"), "0.00")
	eq(t, s(t, late, "lateCash"), "50.00")
	// The account keeps the amount counted
	eq(t, balanceOf(api, o, account), "50.00")
	eq(t, s(t, api.get("/v1/cash-sessions/"+session+"/summary", o).Expect(200), "expected"), "50.00")
	// Sent again: the same sale, nothing counted twice
	again := offline(madeAt, "50.00")
	again["id"] = s(t, sale, "id")
	api.post("/v1/sales-orders", again, o).Expect(200)
	eq(t, s(t, api.get("/v1/cash-sessions/"+session, o).Expect(200), "lateCash"), "50.00")
	// A sale made before any session, with one open now: it joins the open one
	now := openCash(api, o, "0")
	exec(t, o.CompanyID, "update cash_session set opened_at = now() - interval '30 minutes' where tenant_id = @tenant and id = $1", now)
	before := api.post("/v1/sales-orders", offline(time.Now().Add(-5*time.Hour).UTC(), "50.00"), o).Expect(201)
	eq(t, s(t, before, "cashSessionId"), now)
	eq(t, at(before, "lateEntry"), any(false))
	// Made in the open one: as before (the newest session that was open then)
	inOpen := api.post("/v1/sales-orders", offline(time.Now().UTC(), "50.00"), o).Expect(201)
	eq(t, s(t, inOpen, "cashSessionId"), now)
	eq(t, at(inOpen, "lateEntry"), any(false))
	// No session then nor now: a conflict in the queue
	api.post("/v1/cash-sessions/"+now+"/close", M{"closingAmountDeclared": "100.00"}, o).Expect(200)
	api.post("/v1/sales-orders", offline(time.Now().Add(-5*time.Hour).UTC(), "50.00"), o).Problem(409, "cash_session_required")
}

func TestTheOfflineNeedsItsPermission(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "10")
	// A role that sells and opens orders, online only
	api.post("/v1/roles", M{"code": "balcao_online", "name": "Balcão online", "permissionCodes": A{
		"stores.read", "products.read", "partners.read", "partners.create", "payment_methods.read", "sales.read",
		"sales.create", "sales.complete", "cash_sessions.open", "service_orders.read", "service_orders.create"}}, o).Expect(201)
	clerk := api.member(o, "balcao_online")
	openCash(api, clerk, "0")
	body := saleBody(api, clerk, A{M{"productId": a, "quantity": "1"}})
	body["id"], body["complete"] = core.NewID().String(), true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "10.00"}}
	body["offlineAt"] = time.Now().UTC().Format(time.RFC3339)
	api.post("/v1/sales-orders", body, clerk).Problem(403, "forbidden")
	delete(body, "offlineAt")
	api.post("/v1/sales-orders", body, clerk).Expect(201)
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Cliente", "isCustomer": true})
	order := M{"storeId": api.store(clerk), "customerId": customer, "reportedIssue": "Não liga",
		"equipments": []M{{"equipmentType": "Celular"}}, "offlineAt": time.Now().UTC().Format(time.RFC3339)}
	api.post("/v1/service-orders", order, clerk).Problem(403, "forbidden")
	// The system roles that sell have it
	seller := api.member(o, "seller")
	order["offlineAt"] = time.Now().UTC().Format(time.RFC3339)
	api.post("/v1/service-orders", order, seller).Expect(201)
}
