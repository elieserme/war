package e2e_test

// Sales, their stock and money, and the cash sessions (04 §8, §11.1, §11.3, §11.6)

import (
	"bytes"
	"net/http"
	"strconv"
	"strings"
	"sync"
	"testing"

	"decisao/internal/sales"
)

// stocked is a product with 10 in the default warehouse at cost 4
func stocked(api *API, owner *Session, sku, price string) string {
	api.t.Helper()
	id := api.create(owner, "/v1/products", M{"sku": sku, "name": "Produto " + sku, "unitId": api.unitID(owner, "UN"), "salePrice": price})
	warehouse := s(api.t, api.get("/v1/warehouses?isDefault=true", owner).Expect(200), "[0].id")
	api.post("/v1/stock/adjustments", M{"warehouseId": warehouse, "reason": "initial",
		"items": A{M{"productId": id, "quantity": "10", "unitCost": "4"}}}, owner).Expect(201)
	return id
}

func methodID(api *API, session *Session, kind string) string {
	return s(api.t, api.get("/v1/payment-methods?kind="+kind, session).Expect(200), "[0].id")
}

func cashAccount(api *API, session *Session) string {
	return s(api.t, api.get("/v1/payment-methods?kind=cash", session).Expect(200), "[0].financialAccountId")
}

func openCash(api *API, session *Session, opening string) string {
	api.t.Helper()
	return s(api.t, api.post("/v1/cash-sessions/open", M{"storeId": api.store(session),
		"financialAccountId": cashAccount(api, session), "openingAmount": opening}, session).Expect(201), "id")
}

// saleBody is a sale of the first store with these items, to add fields to
func saleBody(api *API, session *Session, items A) M {
	return M{"storeId": api.store(session), "items": items}
}

func available(api *API, owner *Session, product string) string {
	return s(api.t, api.get("/v1/stock/balances?productId="+product, owner).Expect(200), "[0].available")
}

func accountBalance(api *API, owner *Session, account string) string {
	return s(api.t, api.get("/v1/financial-accounts/"+account, owner).Expect(200), "currentBalance")
}

func TestAQuickSaleTakesTheStockAndTheMoney(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a, b := stocked(api, o, "A", "19.90"), stocked(api, o, "B", "149")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "2"}, M{"productId": b, "quantity": "1", "discountPercent": "5"}})
	body["channel"], body["complete"] = "mobile", true
	body["payments"] = A{
		M{"paymentMethodId": methodID(api, o, "pix"), "amount": "100.00"},
		M{"paymentMethodId": methodID(api, o, "cash"), "amount": "81.35", "receivedAmount": "100"},
	}
	// Cash needs the operator's open session
	api.post("/v1/sales-orders", body, o).Problem(409, "cash_session_required")
	session := openCash(api, o, "50")
	// 2 × 19.90 + 149 − 7.45 = 181.35
	id := api.create(o, "/v1/sales-orders", body)
	sale := api.get("/v1/sales-orders/"+id, o).Expect(200)
	eq(t, s(t, sale, "code"), "PV-000001")
	eq(t, s(t, sale, "status"), "completed")
	eq(t, s(t, sale, "subtotal"), "188.80")
	eq(t, s(t, sale, "discountAmount"), "7.45")
	eq(t, s(t, sale, "total"), "181.35")
	eq(t, s(t, sale, "changeAmount"), "18.65")
	eq(t, s(t, sale, "totalCost"), "12.00")
	eq(t, s(t, sale, "cashSessionId"), session)
	eq(t, s(t, sale, "items[0].unitCost"), "4.0000")
	_, has := obj(t, sale)["complete"]
	truth(t, !has, "complete in the answer")
	eq(t, available(api, o, a), "8.0000")
	// Each payment is a receivable already paid in its account
	eqList(t, all(t, api.get("/v1/financial-installments?sourceType=sales_order", o).Expect(200), "status"), "paid", "paid")
	summary := api.get("/v1/cash-sessions/"+session+"/summary", o).Expect(200)
	eq(t, s(t, summary, "cashSales"), "81.35")
	eq(t, s(t, summary, "expected"), "131.35")
	eqList(t, all(t, at(summary, "methods"), "kind"), "cash", "pix")
}

func TestTheGeneralDiscountIsApportionedAndLimited(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	a, b := stocked(api, o, "A", "10"), stocked(api, o, "B", "30")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}, M{"productId": b, "quantity": "1"}})
	body["generalDiscountAmount"] = "3.33"
	calculated := api.post("/v1/sales-orders/calculate", body, o).Expect(200)
	eq(t, s(t, calculated, "total"), "36.67")
	eqList(t, all(t, at(calculated, "items"), "apportionedDiscount"), "0.83", "2.50")
	eqList(t, all(t, at(calculated, "items"), "unitCode"), "UN", "UN")
	// Above 10% needs sales.discount_override
	body["generalDiscountAmount"] = "5"
	api.post("/v1/sales-orders", body, seller).Problem(403, "discount_requires_approval")
	id := api.create(o, "/v1/sales-orders", body)
	eq(t, s(t, api.get("/v1/sales-orders/"+id, o).Expect(200), "approvedDiscountBy"), o.UserID)
}

func TestAConfirmedSaleReservesTheStock(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "10")
	id := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "4"}}))
	quote := api.action("/v1/sales-orders/"+id+"/quote", o).Expect(200)
	eq(t, s(t, quote, "status"), "quote")
	truth(t, isText(quote, "validUntil"), "validUntil")
	eq(t, s(t, api.action("/v1/sales-orders/"+id+"/confirm", o).Expect(200), "status"), "confirmed")
	eq(t, available(api, o, a), "6.0000")
	// Changing the items moves the reservation; more than available is refused
	api.put("/v1/sales-orders/"+id, saleBody(api, o, A{M{"productId": a, "quantity": "11"}}), o).Problem(409, "insufficient_stock")
	api.put("/v1/sales-orders/"+id, saleBody(api, o, A{M{"productId": a, "quantity": "7"}}), o).Expect(204)
	eq(t, available(api, o, a), "3.0000")
	eq(t, s(t, api.post("/v1/sales-orders/"+id+"/cancel", M{"reason": "Desistiu"}, o).Expect(200), "status"), "cancelled")
	eq(t, available(api, o, a), "10.0000")
	api.action("/v1/sales-orders/"+id+"/confirm", o).Expect(409)
}

func TestStoreCreditMakesAnOpenReceivable(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "100")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	body["complete"] = true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "store_credit"), "amount": "100", "installments": 3}}
	api.post("/v1/sales-orders", body, o).Invalid("customerId")
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Maria"})
	body["customerId"] = customer
	id := api.create(o, "/v1/sales-orders", body)
	eq(t, s(t, api.get("/v1/sales-orders/"+id, o).Expect(200), "customerName"), "Maria")
	installments := api.get("/v1/financial-installments?partnerId="+customer, o).Expect(200)
	eqList(t, all(t, installments, "amount"), "33.34", "33.33", "33.33")
	eqList(t, all(t, installments, "status"), "open", "open", "open")
	// Once a part is paid, the sale is only cancelled after reversing it
	api.post("/v1/financial-installments/"+s(t, installments, "[0].id")+"/settle", M{"accountId": cashAccount(api, o)}, o).Expect(200)
	api.post("/v1/sales-orders/"+id+"/cancel", M{"reason": "Devolução"}, o).Problem(409, "title_has_settlements")
}

func TestCancellingACompletedSaleUndoesIt(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "50")
	openCash(api, o, "0")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "2"}})
	body["complete"] = true
	body["payments"] = A{M{"paymentMethodId": methodID(api, o, "cash"), "amount": "100"}}
	id := api.create(o, "/v1/sales-orders", body)
	account := cashAccount(api, o)
	eq(t, accountBalance(api, o, account), "100.00")
	cancelled := api.post("/v1/sales-orders/"+id+"/cancel", M{"reason": "Devolução"}, o).Expect(200)
	eq(t, s(t, cancelled, "status"), "cancelled")
	eq(t, s(t, cancelled, "cancelReason"), "Devolução")
	eq(t, available(api, o, a), "10.0000")
	eq(t, accountBalance(api, o, account), "0.00")
	eqList(t, all(t, api.get("/v1/financial-titles?sourceType=sales_order", o).Expect(200), "status"), "cancelled")
	eqList(t, all(t, api.get("/v1/stock/movements?sourceId="+id, o).Expect(200), "reason"), "sale_return", "sale")
}

func TestASaleIsCompletedByItsAction(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "25")
	id := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "2"}}))
	api.action("/v1/sales-orders/"+id+"/confirm", o).Expect(200)
	pix := methodID(api, o, "pix")
	path := "/v1/sales-orders/" + id + "/complete"
	api.post(path, M{"payments": A{M{"paymentMethodId": pix, "amount": "49"}}}, o).Invalid("payments")
	api.post(path, M{}, o).Invalid("payments")
	completed := api.post(path, M{"payments": A{M{"paymentMethodId": pix, "amount": "50"}}}, o).Expect(200)
	eq(t, s(t, completed, "status"), "completed")
	eq(t, s(t, completed, "paidAmount"), "50.00")
	eq(t, size(t, at(completed, "payments")), 1)
	// The reservation became the exit
	balances := api.get("/v1/stock/balances?productId="+a, o).Expect(200)
	eq(t, s(t, balances, "[0].quantity"), "8.0000")
	eq(t, s(t, balances, "[0].available"), "8.0000")
	api.action(path, o).Problem(409, "invalid_status")
	api.delete("/v1/sales-orders/"+id, o).Problem(409, "invalid_status")
}

func TestTheCashIsClosedWithTheDifference(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sl := api.member(o, "seller")
	a := stocked(api, o, "A", "30")
	session := openCash(api, sl, "100")
	store := api.store(sl)
	api.post("/v1/cash-sessions/open", M{"storeId": store, "financialAccountId": cashAccount(api, sl)}, sl).Problem(409, "cash_session_open")
	eq(t, s(t, api.get("/v1/cash-sessions/current?storeId="+store, sl).Expect(200), "id"), session)
	body := saleBody(api, sl, A{M{"productId": a, "quantity": "1"}})
	body["complete"] = true
	body["payments"] = A{M{"paymentMethodId": methodID(api, sl, "cash"), "amount": "30", "receivedAmount": "50"}}
	api.create(sl, "/v1/sales-orders", body)
	supply := api.post("/v1/cash-sessions/"+session+"/supply", M{"amount": "20", "description": "Troco"}, sl).Expect(200)
	eq(t, s(t, supply, "kind"), "cash_supply")
	eq(t, s(t, supply, "description"), "Suprimento: Troco")
	withdrawal := api.post("/v1/cash-sessions/"+session+"/withdrawal", M{"amount": "40"}, sl).Expect(200)
	eq(t, s(t, withdrawal, "kind"), "cash_withdrawal")
	eq(t, s(t, withdrawal, "description"), "Sangria")
	// 100 + 30 + 20 − 40 = 110; counted 108
	closed := api.post("/v1/cash-sessions/"+session+"/close", M{"closingAmountDeclared": "108"}, sl).Expect(200)
	eq(t, s(t, closed, "status"), "closed")
	eq(t, s(t, closed, "closingAmountExpected"), "110.00")
	eq(t, s(t, closed, "difference"), "-2.00")
	eq(t, s(t, closed, "closingSummary[0].amount"), "30.00")
	adjustments := api.get("/v1/financial-transactions?cashSessionId="+session+"&kind=cash_closing_adjustment", o).Expect(200)
	eqList(t, all(t, adjustments, "direction"), "debit")
	api.get("/v1/cash-sessions/current?storeId="+store, sl).Expect(404)
	api.post("/v1/cash-sessions/"+session+"/close", M{"closingAmountDeclared": "1"}, sl).Problem(409, "invalid_status")
	// The owner sees every session; another operator only theirs
	eqList(t, all(t, api.get("/v1/cash-sessions", o).Expect(200), "id"), session)
	other := api.member(o, "seller")
	eqJSON(t, api.get("/v1/cash-sessions", other).Expect(200), `[]`)
	api.get("/v1/cash-sessions/"+session, other).Expect(404)
}

func TestASellerSeesOnlyTheirSales(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	seller := api.member(o, "seller")
	a := stocked(api, o, "A", "10")
	mine := api.create(seller, "/v1/sales-orders", saleBody(api, seller, A{M{"productId": a, "quantity": "1"}}))
	others := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "1"}}))
	eqList(t, all(t, api.get("/v1/sales-orders", seller).Expect(200), "id"), mine)
	api.get("/v1/sales-orders/"+others, seller).Expect(404)
	api.action("/v1/sales-orders/"+others+"/quote", seller).Expect(404)
	truth(t, at(api.get("/v1/sales-orders/"+mine, seller).Expect(200), "totalCost") == nil, "the seller sees no cost")
	eq(t, size(t, api.get("/v1/sales-orders", o).Expect(200)), 2)
}

func TestASaleIsDuplicatedAndPrinted(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "90.25")
	id := api.create(o, "/v1/sales-orders", saleBody(api, o, A{M{"productId": a, "quantity": "2", "unitPrice": "90"}}))
	duplicate := api.action("/v1/sales-orders/"+id+"/duplicate", o)
	truth(t, strings.Contains(duplicate.Header.Get("Location"), "/v1/sales-orders/"), duplicate.Header)
	copied := duplicate.Expect(201)
	eq(t, s(t, copied, "status"), "draft")
	eq(t, s(t, copied, "code"), "PV-000002")
	copyID := s(t, copied, "id")
	eq(t, s(t, api.get("/v1/sales-orders/"+copyID, o).Expect(200), "items[0].unitPrice"), "90.25")
	print := api.get("/v1/sales-orders/"+copyID+"/print", o).Expect(200)
	eq(t, s(t, print, "company.document"), o.CompanyID)
	eq(t, s(t, print, "customer.name"), "Consumidor final")
	eq(t, s(t, print, "totalInWords"), "cento e oitenta reais e cinquenta centavos")
	eq(t, s(t, print, "order.code"), "PV-000002")
}

func TestACardFeeIsAnExpense(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "200")
	card := methodID(api, o, "credit_card")
	cardMethod := obj(t, api.get("/v1/payment-methods/"+card, o).Expect(200))
	cardMethod["feePercent"] = "3.5"
	api.put("/v1/payment-methods/"+card, cardMethod, o).Expect(204)
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	body["complete"] = true
	body["payments"] = A{M{"paymentMethodId": card, "amount": "200", "installments": 3}}
	id := api.create(o, "/v1/sales-orders", body)
	account := s(t, cardMethod, "financialAccountId")
	transactions := api.get("/v1/financial-transactions?accountId="+account, o).Expect(200)
	eqList(t, all(t, transactions, "kind"), "fee", "settlement")
	eq(t, s(t, transactions, "[0].amount"), "7.00")
	eq(t, accountBalance(api, o, account), "193.00")
	titles := api.get("/v1/financial-titles?sourceType=sales_order&sourceId="+id, o).Expect(200)
	eq(t, s(t, titles, "[0].installments[0].feeAmount"), "7.00")
	// Cancelling reverses the settlement and the fee
	api.post("/v1/sales-orders/"+id+"/cancel", M{"reason": "Erro"}, o).Expect(200)
	eq(t, accountBalance(api, o, account), "0.00")
}

func TestAQuotePastItsValidityExpires(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a := stocked(api, o, "A", "10")
	body := saleBody(api, o, A{M{"productId": a, "quantity": "1"}})
	body["status"], body["issueDate"] = "quote", "2026-01-01"
	id := api.create(o, "/v1/sales-orders", body)
	quote := api.get("/v1/sales-orders/"+id, o).Expect(200)
	eq(t, s(t, quote, "status"), "quote")
	eq(t, s(t, quote, "validUntil"), "2026-01-16")
	api.action("/v1/sales-orders/"+id+"/confirm", o).Problem(409, "quote_expired")
	expired, err := sales.ExpireQuotes(t.Context(), api.app.DB)
	truth(t, err == nil && expired >= 1, "the job: ", expired, err)
	eq(t, s(t, api.get("/v1/sales-orders/"+id, o).Expect(200), "status"), "expired")
	eq(t, s(t, api.post("/v1/sales-orders/"+id+"/cancel", M{"reason": "Venceu"}, o).Expect(200), "status"), "cancelled")
}

func TestParallelSalesGetGaplessNumbers(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	products := []string{stocked(api, o, "A", "10"), stocked(api, o, "B", "10")}
	pix := methodID(api, o, "pix")
	store := api.store(o)
	// 20 at once, above the write slots of the company (TENANT_WRITE_MAX_CONCURRENT): the
	// others wait for a slot, and every one is sold
	statuses := make([]int, 20)
	var wg sync.WaitGroup
	for n := range statuses {
		body := jsonOf(M{"storeId": store, "complete": true,
			"items":    A{M{"productId": products[n%2], "quantity": "1"}},
			"payments": A{M{"paymentMethodId": pix, "amount": "10.00"}}})
		wg.Go(func() {
			request, _ := http.NewRequest("POST", api.base+"/v1/sales-orders", bytes.NewReader([]byte(body)))
			request.Header.Set("Authorization", "Bearer "+o.Access)
			request.Header.Set("Content-Type", "application/json")
			response, err := api.http.Do(request)
			if err != nil {
				return
			}
			response.Body.Close()
			statuses[n] = response.StatusCode
		})
	}
	wg.Wait()
	for _, status := range statuses {
		truth(t, status == 201, statuses)
	}
	var expected []string
	for n := 1; n <= 20; n++ {
		expected = append(expected, strconv.Itoa(n))
	}
	eqList(t, all(t, api.get("/v1/sales-orders?size=50&sort=number", o).Expect(200), "number"), expected...)
	for _, p := range products {
		eq(t, available(api, o, p), "0.0000")
	}
}
