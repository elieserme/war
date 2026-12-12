package e2e_test

// Service orders: the states, their stock and money (04 §9, §11.4)

import (
	"encoding/base64"
	"slices"
	"strings"
	"testing"
)

// part is a part with 5 in stock at cost 20, sold for 50
func part(api *API, owner *Session) string {
	api.t.Helper()
	id := api.create(owner, "/v1/products", M{"sku": "TELA", "name": "Tela", "unitId": api.unitID(owner, "UN"), "salePrice": "50"})
	warehouse := s(api.t, api.get("/v1/warehouses?isDefault=true", owner).Expect(200), "[0].id")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial",
		"items": A{M{"productId": id, "quantity": "5", "unitCost": "20"}}}, owner).Expect(201)
	return id
}

func labor(api *API, owner *Session) string {
	return api.create(owner, "/v1/products", M{"sku": "MAO", "name": "Mão de obra", "kind": "service",
		"unitId": api.unitID(owner, "HR"), "salePrice": "80"})
}

func customer(api *API, owner *Session) string {
	return api.create(owner, "/v1/partners", M{"personType": "individual", "name": "Carlos", "phone": "11999990000"})
}

func serviceOrder(api *API, session *Session, customer string, items A) M {
	return M{"customerId": customer, "storeId": api.store(session), "reportedIssue": "Não liga",
		"equipments": A{M{"equipmentType": "Celular", "model": "X10", "serialNumber": "SN-123", "passwordHint": "1234"}},
		"items":      items}
}

func moveTo(api *API, session *Session, id, to string, expected int) {
	api.t.Helper()
	api.post("/v1/service-orders/"+id+"/status", M{"status": to}, session).Expect(expected)
}

func act(api *API, session *Session, id, action string, body any) *Reply {
	api.t.Helper()
	return api.post("/v1/service-orders/"+id+"/"+action, body, session)
}

func partnerSummary(api *API, owner *Session, partner string) any {
	return api.get("/v1/partners/"+partner+"/summary", owner).Expect(200)
}

func TestAnOrderGoesFromOpenToDelivered(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	p := part(api, o)
	c := customer(api, o)
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{
		M{"productId": p, "quantity": "1"}, M{"productId": labor(api, o), "quantity": "1.5"}}))
	order := api.get("/v1/service-orders/"+id, o).Expect(200)
	eq(t, s(t, order, "code"), "OS-000001")
	eq(t, s(t, order, "status"), "open")
	eq(t, s(t, order, "contactName"), "Carlos")
	eqList(t, all(t, at(order, "items"), "kind"), "product", "service")
	eq(t, s(t, order, "subtotalProducts"), "50.00")
	eq(t, s(t, order, "subtotalServices"), "120.00")
	eq(t, s(t, order, "total"), "170.00")
	eqList(t, all(t, at(order, "history"), "toStatus"), "open")
	moveTo(api, o, id, "diagnosing", 200)
	moveTo(api, o, id, "awaiting_approval", 200)
	// approved only by the customer's answer
	moveTo(api, o, id, "in_progress", 409)
	approved := act(api, o, id, "approval", M{"approved": true, "approvedByName": "Carlos", "channel": "whatsapp"}).Expect(200)
	eq(t, s(t, approved, "status"), "approved")
	eq(t, s(t, approved, "approvalStatus"), "approved")
	// At work, the part is reserved; completed, it leaves the stock
	moveTo(api, o, id, "in_progress", 200)
	eq(t, available(api, o, p), "4.0000")
	act(api, o, id, "complete", M{}).Invalid("solution")
	completed := act(api, o, id, "complete", M{"solution": "Troca da tela", "warrantyDays": 30}).Expect(200)
	eq(t, s(t, completed, "status"), "completed")
	s(t, completed, "warrantyUntil")
	eq(t, s(t, completed, "items[0].stockApplied"), "true")
	eq(t, s(t, completed, "items[0].unitCost"), "20.0000")
	stock := balance(api, o, "productId="+p)
	eq(t, s(t, stock, "[0].quantity"), "4.0000")
	eq(t, s(t, stock, "[0].reserved"), "0.0000")
	// Delivered with the payments covering the total; services weigh more
	pix := methodID(api, o, "pix")
	act(api, o, id, "deliver", M{"payments": A{M{"paymentMethodId": pix, "amount": "100"}}}).Expect(422)
	delivered := act(api, o, id, "deliver", M{"payments": A{M{"paymentMethodId": pix, "amount": "170"}}}).Expect(200)
	eq(t, s(t, delivered, "status"), "delivered")
	eq(t, s(t, delivered, "paidAmount"), "170.00")
	eqList(t, all(t, at(delivered, "history"), "toStatus"),
		"open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed", "delivered")
	titles := api.get("/v1/financial-titles?sourceType=service_order", o).Expect(200)
	eq(t, s(t, titles, "[0].categoryId"), category(api, o, "1.02"))
	eq(t, s(t, titles, "[0].status"), "paid")
	moveTo(api, o, id, "in_progress", 409)
	summary := partnerSummary(api, o, c)
	eq(t, s(t, summary, "openServiceOrders"), "0")
	eq(t, s(t, summary, "openReceivable"), "0.00")
	// In a list too, each order with its own history (read for the whole page at once)
	other := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{M{"productId": p, "quantity": "1"}}))
	histories := map[string][]string{}
	for _, each := range arr(t, api.get("/v1/service-orders", o).Expect(200)) {
		histories[s(t, each, "id")] = all(t, at(each, "history"), "toStatus")
	}
	eqList(t, histories[id], "open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed", "delivered")
	eqList(t, histories[other], "open")
}

func TestARejectedQuoteIsCompletedWithTheDiagnosis(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	moveTo(api, o, id, "diagnosing", 200)
	moveTo(api, o, id, "awaiting_approval", 200)
	rejected := act(api, o, id, "approval", M{"approved": false}).Expect(200)
	eq(t, s(t, rejected, "status"), "awaiting_approval")
	eq(t, s(t, rejected, "approvalStatus"), "rejected")
	eq(t, s(t, act(api, o, id, "complete", M{"diagnosis": "Placa queimada"}).Expect(200), "status"), "completed")
	// Nothing to charge: delivered without payments
	eq(t, s(t, act(api, o, id, "deliver", M{}).Expect(200), "status"), "delivered")
}

func TestReopeningAndCancellingGiveThePartsBack(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	p := part(api, o)
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{M{"productId": p, "quantity": "2"}}))
	moveTo(api, o, id, "in_progress", 200)
	act(api, o, id, "complete", M{"solution": "Feito"}).Expect(200)
	eq(t, available(api, o, p), "3.0000")
	// Reopened: the parts come back and are reserved again
	moveTo(api, o, id, "in_progress", 200)
	stock := balance(api, o, "productId="+p)
	eq(t, s(t, stock, "[0].quantity"), "5.0000")
	eq(t, s(t, stock, "[0].reserved"), "2.0000")
	// Items change while at work; the reservation follows
	changed := api.put("/v1/service-orders/"+id+"/items", M{"items": A{M{"productId": p, "quantity": "1"}}}, o).Expect(200)
	eq(t, s(t, changed, "total"), "50.00")
	eq(t, available(api, o, p), "4.0000")
	cancelled := act(api, o, id, "cancel", M{"reason": "Cliente desistiu"}).Expect(200)
	eq(t, s(t, cancelled, "status"), "cancelled")
	eq(t, s(t, cancelled, "stockReserved"), "false")
	eq(t, available(api, o, p), "5.0000")
	eqList(t, all(t, api.get("/v1/stock/movements?sourceId="+id, o).Expect(200), "reason"), "service_order_return", "service_order")
}

func TestAPaymentTermMakesAnOpenReceivable(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	c := customer(api, o)
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, c, A{M{"productId": labor(api, o), "quantity": "1"}}))
	moveTo(api, o, id, "in_progress", 200)
	act(api, o, id, "complete", M{"solution": "Feito"}).Expect(200)
	act(api, o, id, "deliver", M{}).Invalid("payments")
	term := s(t, api.get("/v1/payment-terms?name=30/60", o).Expect(200), "[0].id")
	act(api, o, id, "deliver", M{"paymentTermId": term}).Expect(200)
	installments := api.get("/v1/financial-installments?partnerId="+c, o).Expect(200)
	eqList(t, all(t, installments, "amount"), "40.00", "40.00")
	eqList(t, all(t, installments, "status"), "open", "open")
	eq(t, s(t, partnerSummary(api, o, c), "openReceivable"), "80.00")
}

func TestEachOneSeesTheirOrders(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	technician := api.member(o, "technician")
	other := api.member(o, "technician")
	seller := api.member(o, "seller")
	id := api.create(seller, "/v1/service-orders", serviceOrder(api, seller, customer(api, o), A{}))
	assign := M{"technicianId": technician.UserID}
	act(api, o, id, "assign", assign).Expect(200)
	act(api, seller, id, "assign", assign).Expect(403)
	// The technician sees the password; the seller who opened it does not; another technician not at all
	path := "/v1/service-orders/" + id
	eq(t, s(t, api.get(path, technician).Expect(200), "equipments[0].passwordHint"), "1234")
	truth(t, at(api.get(path, seller).Expect(200), "equipments[0].passwordHint") == nil, "the seller sees the password")
	api.get(path, other).Expect(404)
	eq(t, size(t, api.get("/v1/service-orders", other).Expect(200)), 0)
	eq(t, s(t, find(t, api.get("/v1/service-orders/board", technician).Expect(200), "status", "open"), "count"), "1")
	eq(t, s(t, find(t, api.get("/v1/service-orders/board", other).Expect(200), "status", "open"), "count"), "0")
}

func TestOrdersAreSearchedByTheEquipment(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	for q, expected := range map[string][]string{"sn-12": {id}, "carl": {id}, "nada": nil} {
		eqList(t, all(t, api.get("/v1/service-orders?q="+q, o).Expect(200), "id"), expected...)
	}
	changed := api.put("/v1/service-orders/"+id+"/equipments", M{"equipments": A{M{"equipmentType": "Notebook", "serialNumber": "ABC"}}}, o).Expect(200)
	eqList(t, all(t, at(changed, "equipments"), "equipmentType"), "Notebook")
	// The opening hours of the store go on the print; up to 500 characters
	store := api.store(o)
	api.put("/v1/stores/"+store, M{"name": "Matriz", "openingHours": strings.Repeat("x", 501)}, o).Expect(422)
	api.put("/v1/stores/"+store, M{"name": "Matriz", "openingHours": "Seg a sex, 8h às 18h"}, o).Expect(204)
	print := api.get("/v1/service-orders/"+id+"/print", o).Expect(200)
	eq(t, s(t, print, "customer.name"), "Carlos")
	eq(t, s(t, print, "order.code"), "OS-000001")
	eq(t, s(t, print, "store.openingHours"), "Seg a sex, 8h às 18h")
	eqJSON(t, at(print, "store.address"), `null`)
	// The store's own address and phone go on its documents
	api.put("/v1/stores/"+store, M{"name": "Matriz", "phone": "1133334444", "street": "Rua A", "number": "10", "city": "Campinas", "state": "SP"}, o).Expect(204)
	print = api.get("/v1/service-orders/"+id+"/print", o).Expect(200)
	eq(t, s(t, print, "store.address"), "Rua A, 10 — Campinas/SP")
	eq(t, s(t, print, "store.phone"), "1133334444")
}

func TestTheCustomerSignsOnDelivery(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	signed := api.send("PUT", "/v1/service-orders/"+id+"/signature",
		fileForm(pngImage(), "tecnico.png", "image/png", "kind", "technician"), o.Access).Expect(200)
	s(t, signed, "technicianSignatureUrl")
	moveTo(api, o, id, "in_progress", 200)
	act(api, o, id, "complete", M{"solution": "Feito"}).Expect(200)
	signature := "data:image/png;base64," + base64.StdEncoding.EncodeToString(pngImage())
	delivered := act(api, o, id, "deliver", M{"signature": signature}).Expect(200)
	eq(t, s(t, delivered, "status"), "delivered")
	s(t, delivered, "customerSignatureUrl")
	truth(t, slices.Contains(all(t, api.get("/v1/service-orders/"+id+"/revisions", o).Expect(200), "type"), "update"), "an update in the history")
}

func TestPhotosAndPDFsAreAttachedToAnOrder(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	other := api.member(o, "technician")
	id := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	path := "/v1/service-orders/" + id + "/attachments"
	// A photo keeps a thumbnail; a PDF is kept as sent; the kind follows the content
	photo := api.send("POST", path, fileForm(pngImage(), "x.png", "image/png", "description", "Tela trincada", "fileName", "entrada.png"), o.Access).Expect(201)
	eq(t, s(t, photo, "kind"), "photo")
	eq(t, s(t, photo, "fileName"), "entrada.png")
	eq(t, s(t, photo, "description"), "Tela trincada")
	s(t, photo, "thumbUrl")
	pdf := api.send("POST", path, fileForm([]byte("%PDF-1.4\n%%EOF\n"), "laudo.pdf", "application/pdf", "fileName", "laudo.pdf"), o.Access).Expect(201)
	eq(t, s(t, pdf, "kind"), "document")
	eq(t, s(t, pdf, "contentType"), "application/pdf")
	truth(t, at(pdf, "thumbUrl") == nil, "a PDF has no thumbnail")
	eqList(t, all(t, api.get(path, o).Expect(200), "id"), s(t, photo, "id"), s(t, pdf, "id"))
	// Neither text, nor a kind out of the list
	api.send("POST", path, fileForm([]byte("hello"), "a.txt", "text/plain"), o.Access).Problem(415, "unsupported_media_type")
	api.send("POST", path, fileForm(pngImage(), "x.png", "image/png", "kind", "selfie"), o.Access).Invalid("kind")
	// Who does not see the order does not see its files either
	api.get(path, other).Expect(404)
	api.send("POST", path, fileForm(pngImage(), "x.png", "image/png"), other.Access).Expect(404)
	// Removed, it leaves the list; another order's attachment is not found here
	api.send("DELETE", path+"/"+s(t, pdf, "id"), nil, o.Access).Expect(204)
	eqList(t, all(t, api.get(path, o).Expect(200), "id"), s(t, photo, "id"))
	second := api.create(o, "/v1/service-orders", serviceOrder(api, o, customer(api, o), A{}))
	api.send("DELETE", "/v1/service-orders/"+second+"/attachments/"+s(t, photo, "id"), nil, o.Access).Expect(404)
	// A cancelled order takes no more files
	api.post("/v1/service-orders/"+id+"/cancel", M{"reason": "Desistiu"}, o).Expect(200)
	api.send("POST", path, fileForm(pngImage(), "x.png", "image/png"), o.Access).Problem(409, "invalid_status")
}
