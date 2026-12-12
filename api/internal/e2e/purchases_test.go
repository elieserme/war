package e2e_test

// Purchase orders and receipts (04 §7, §11.1, §11.5)

import (
	"fmt"
	"net/http"
	"strings"
	"sync"
	"testing"
)

func supplier(api *API, session *Session) string {
	return api.create(session, "/v1/partners", M{"personType": "company", "document": numericCNPJ(), "name": "Fornecedor", "isSupplier": true})
}

func purchaseProduct(api *API, session *Session, sku string) string {
	return api.create(session, "/v1/products", M{"sku": sku, "name": "Produto " + sku,
		"unitId": api.unitID(session, "UN"), "salePrice": "20", "costPrice": "5"})
}

func purchaseOrder(supplier, store string, items A) M {
	return M{"supplierId": supplier, "storeId": store, "items": items, "freightAmount": "10"}
}

func firstWarehouse(api *API, session *Session) string {
	return s(api.t, api.get("/v1/warehouses", session).Expect(200), "[0].id")
}

const invoiceKey = "35261011444777000161550010000000011000000019"

func TestTheOrderTotalsAreComputedByTheServer(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	a, b := purchaseProduct(api, o, "A"), purchaseProduct(api, o, "B")
	store := api.store(o)
	body := purchaseOrder(supplier(api, o), store, A{
		M{"productId": a, "quantity": "3", "unitCost": "3.3333", "discountAmount": "1"},
		M{"productId": b, "quantity": "2", "unitCost": "5"},
	})
	body["total"], body["status"] = "1", "received"
	id := api.create(o, "/v1/purchase-orders", body)
	// 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
	order := api.get("/v1/purchase-orders/"+id, o).Expect(200)
	eq(t, s(t, order, "code"), "PC-000001")
	eq(t, s(t, order, "status"), "draft")
	eq(t, s(t, order, "warehouseId"), firstWarehouse(api, o))
	eq(t, s(t, order, "subtotal"), "20.00")
	eq(t, s(t, order, "discountAmount"), "1.00")
	eq(t, s(t, order, "total"), "29.00")
	eqList(t, all(t, at(order, "items"), "line"), "1", "2")
	eq(t, s(t, order, "items[0].total"), "9.00")
	eq(t, s(t, order, "items[0].description"), "Produto A")
	// A discount over the value of the item is refused
	api.post("/v1/purchase-orders", purchaseOrder(supplier(api, o), store,
		A{M{"productId": a, "quantity": "1", "unitCost": "2", "discountAmount": "3"}}), o).Invalid("items[0].discountAmount")
	api.post("/v1/purchase-orders", purchaseOrder(supplier(api, o), store, A{}), o).Invalid("items")
}

func TestAReceiptOfAnOrderMovesTheStockAndTheCosts(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sup := supplier(api, o)
	a, b := purchaseProduct(api, o, "A"), purchaseProduct(api, o, "B")
	store := api.store(o)
	id := api.create(o, "/v1/purchase-orders", purchaseOrder(sup, store, A{
		M{"productId": a, "quantity": "10", "unitCost": "3"}, M{"productId": b, "quantity": "5", "unitCost": "2"}}))
	// Only a sent order is received
	api.action("/v1/purchase-orders/"+id+"/receive", o).Expect(409)
	eq(t, s(t, api.action("/v1/purchase-orders/"+id+"/send", o).Expect(200), "status"), "sent")
	api.put("/v1/purchase-orders/"+id, purchaseOrder(sup, store, A{M{"productId": a, "quantity": "1", "unitCost": "1"}}), o).Expect(409)
	receive := api.action("/v1/purchase-orders/"+id+"/receive", o)
	truth(t, strings.Contains(receive.Header.Get("Location"), "/v1/purchase-receipts/"), receive.Header)
	receipt := receive.Expect(201)
	eq(t, s(t, receipt, "code"), "REC-000001")
	eq(t, s(t, receipt, "status"), "draft")
	eq(t, size(t, at(receipt, "items")), 2)
	receiptID := s(t, receipt, "id")
	// Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
	api.put("/v1/purchase-receipts/"+receiptID, M{
		"purchaseOrderId": id, "supplierId": sup, "warehouseId": s(t, receipt, "warehouseId"),
		"freightAmount": "10", "invoiceKey": invoiceKey,
		"items": A{M{"purchaseOrderItemId": s(t, receipt, "items[0].purchaseOrderItemId"), "productId": a, "quantity": "4",
			"unitCost": "3", "updateSalePrice": true, "newSalePrice": "25"}},
	}, o).Expect(204)
	saved := api.get("/v1/purchase-receipts/"+receiptID, o).Expect(200)
	eq(t, s(t, saved, "total"), "22.00")
	eq(t, s(t, saved, "items[0].apportionedCosts"), "10.00")
	confirmed := api.action("/v1/purchase-receipts/"+receiptID+"/confirm", o).Expect(200)
	eq(t, s(t, confirmed, "status"), "confirmed")
	truth(t, isText(confirmed, "receivedAt"), "receivedAt")
	// (12 + 10) / 4 = 5.5
	bal := api.get("/v1/stock/balances?productId="+a, o).Expect(200)
	eq(t, s(t, bal, "[0].quantity"), "4.0000")
	eq(t, s(t, bal, "[0].averageCost"), "5.5000")
	prod := api.get("/v1/products/"+a, o).Expect(200)
	eq(t, s(t, prod, "costPrice"), "5.5000")
	eq(t, s(t, prod, "salePrice"), "25.00")
	order := api.get("/v1/purchase-orders/"+id, o).Expect(200)
	eq(t, s(t, order, "status"), "partially_received")
	eq(t, s(t, order, "items[0].receivedQuantity"), "4.0000")
	// A second receipt gets what is left, without the freight; receiving more is refused
	second := api.action("/v1/purchase-orders/"+id+"/receive", o).Expect(201)
	eq(t, s(t, second, "freightAmount"), "0.00")
	eqList(t, all(t, at(second, "items"), "quantity"), "6.0000", "5.0000")
	secondID := s(t, second, "id")
	more := clone(second)
	obj(t, at(more, "items[0]"))["quantity"] = "7"
	api.put("/v1/purchase-receipts/"+secondID, more, o).Expect(204)
	api.action("/v1/purchase-receipts/"+secondID+"/confirm", o).Invalid("items[0].quantity")
	api.put("/v1/purchase-receipts/"+secondID, second, o).Expect(204)
	api.action("/v1/purchase-receipts/"+secondID+"/confirm", o).Expect(200)
	eq(t, s(t, api.get("/v1/purchase-orders/"+id, o).Expect(200), "status"), "received")
	// Cancelling takes the goods back out and reopens the order
	eq(t, s(t, api.action("/v1/purchase-receipts/"+secondID+"/cancel", o).Expect(200), "status"), "cancelled")
	eq(t, s(t, api.get("/v1/purchase-orders/"+id, o).Expect(200), "status"), "partially_received")
	eq(t, s(t, api.get("/v1/stock/balances?productId="+b, o).Expect(200), "[0].quantity"), "0.0000")
	// Several products in one call (the cards of a list in the app, 07 §8); an id that is not one is a 400
	ids := all(t, api.get("/v1/stock/balances?productId="+a+"&productId="+b, o).Expect(200), "productId")
	truth(t, len(ids) == 2 && ids[0] != ids[1] && (ids[0] == a || ids[0] == b) && (ids[1] == a || ids[1] == b), "the balances of both products")
	api.get("/v1/stock/balances?productId="+a+"&productId=x", o).Expect(400)
	// With a confirmed receipt the order is no longer cancelled
	api.post("/v1/purchase-orders/"+id+"/cancel", M{"reason": "Desistência"}, o).Expect(409)
}

func TestAnInvoiceIsReceivedOnce(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	body := M{
		"supplierId": supplier(api, o), "warehouseId": firstWarehouse(api, o), "invoiceKey": invoiceKey,
		"items": A{M{"productId": purchaseProduct(api, o, "A"), "quantity": "1", "unitCost": "2"}},
	}
	id := api.create(o, "/v1/purchase-receipts", body)
	api.post("/v1/purchase-receipts", body, o).Expect(409)
	short := obj(t, clone(body))
	short["invoiceKey"] = "123"
	api.post("/v1/purchase-receipts", short, o).Invalid("invoiceKey")
	// Once cancelled, the invoice may be received again
	api.action("/v1/purchase-receipts/"+id+"/cancel", o).Expect(200)
	api.create(o, "/v1/purchase-receipts", body)
}

func TestAConfirmedReceiptMakesThePayable(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sup := supplier(api, o)
	term := s(t, api.get("/v1/payment-terms?name=30/60", o).Expect(200), "[0].id")
	id := api.create(o, "/v1/purchase-receipts", M{
		"supplierId": sup, "warehouseId": firstWarehouse(api, o), "invoiceNumber": "123",
		"invoiceDate": "2026-10-01", "paymentTermId": term, "freightAmount": "0.01",
		"items": A{M{"productId": purchaseProduct(api, o, "A"), "quantity": "10", "unitCost": "10"}},
	})
	api.action("/v1/purchase-receipts/"+id+"/confirm", o).Expect(200)
	title := at(api.get("/v1/financial-titles?sourceType=purchase_receipt", o).Expect(200), "[0]")
	eq(t, s(t, title, "kind"), "payable")
	eq(t, s(t, title, "partnerId"), sup)
	eq(t, s(t, title, "totalAmount"), "100.01")
	eq(t, s(t, title, "documentNumber"), "123")
	eq(t, s(t, title, "description"), "Compra REC-000001 (NF 123)")
	eqList(t, all(t, at(title, "installments"), "amount"), "50.01", "50.00")
	eqList(t, all(t, at(title, "installments"), "dueDate"), "2026-10-31", "2026-11-30")
	// A title of a document is changed through it
	api.delete("/v1/financial-titles/"+s(t, title, "id"), o).Problem(409, "source_document")
	// Paid in part, the receipt is only cancelled after reversing the settlement
	installment := s(t, api.get("/v1/financial-installments?sourceType=purchase_receipt", o).Expect(200), "[0].id")
	bank := api.create(o, "/v1/financial-accounts", M{"name": "Banco", "kind": "checking"})
	settled := api.post("/v1/financial-installments/"+installment+"/settle", M{"accountId": bank, "amount": "10"}, o).Expect(200)
	eq(t, s(t, settled, "status"), "partial")
	api.action("/v1/purchase-receipts/"+id+"/cancel", o).Problem(409, "title_has_settlements")
	transaction := s(t, api.get("/v1/financial-transactions?accountId="+bank, o).Expect(200), "[0].id")
	api.action("/v1/financial-transactions/"+transaction+"/reverse", o).Expect(200)
	api.action("/v1/purchase-receipts/"+id+"/cancel", o).Expect(200)
	eq(t, s(t, api.get("/v1/financial-titles?sourceType=purchase_receipt", o).Expect(200), "[0].status"), "cancelled")
}

func TestAnOrderIsCancelledWithAReason(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	id := api.create(o, "/v1/purchase-orders", purchaseOrder(supplier(api, o), api.store(o),
		A{M{"productId": purchaseProduct(api, o, "A"), "quantity": "1", "unitCost": "1"}}))
	api.post("/v1/purchase-orders/"+id+"/cancel", M{}, o).Invalid("reason")
	cancelled := api.post("/v1/purchase-orders/"+id+"/cancel", M{"reason": "Fornecedor sem estoque"}, o).Expect(200)
	eq(t, s(t, cancelled, "status"), "cancelled")
	eq(t, s(t, cancelled, "cancelReason"), "Fornecedor sem estoque")
	api.action("/v1/purchase-orders/"+id+"/send", o).Expect(409)
	api.delete("/v1/purchase-orders/"+id, o).Expect(409)
}

func TestTheSupplierMustBeOne(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	customer := api.create(o, "/v1/partners", M{"personType": "individual", "name": "Maria", "isCustomer": true})
	api.post("/v1/purchase-orders", purchaseOrder(customer, api.store(o),
		A{M{"productId": purchaseProduct(api, o, "A"), "quantity": "1", "unitCost": "1"}}), o).Invalid("supplierId")
}

func TestPurchasesNeedTheirPermissions(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	keeper := api.member(o, "stock_keeper")
	seller := api.member(o, "seller")
	id := api.create(keeper, "/v1/purchase-orders", purchaseOrder(supplier(api, o), api.store(o),
		A{M{"productId": purchaseProduct(api, o, "A"), "quantity": "1", "unitCost": "1"}}))
	// The stock keeper orders but does not approve
	api.action("/v1/purchase-orders/"+id+"/send", keeper).Expect(403)
	api.get("/v1/purchase-orders", seller).Expect(403)
}

// Receipts of the same product confirmed at once end as if confirmed one after the other
// (09 §5.1): the balance, the average cost of the balance and of the product, and the
// movements chained by balanceAfter, whatever order the database took them in
func TestParallelReceiptsKeepTheAverageCost(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sup, warehouse := supplier(api, o), firstWarehouse(api, o)
	for round := range 5 {
		p := purchaseProduct(api, o, fmt.Sprintf("P%d", round))
		// 10 × 10.00 and 30 × 14.00: (100 + 420) / 40 = 13.0000 in either order (10 → 13, or 14 → 13)
		receipts := []string{}
		for _, item := range []M{{"quantity": "10", "unitCost": "10.00"}, {"quantity": "30", "unitCost": "14.00"}} {
			item["productId"] = p
			receipts = append(receipts, api.create(o, "/v1/purchase-receipts", M{"supplierId": sup, "warehouseId": warehouse,
				"items": A{item}}))
		}
		statuses := make([]int, len(receipts))
		ready := make(chan struct{})
		var wg sync.WaitGroup
		for i, id := range receipts {
			wg.Go(func() {
				request, _ := http.NewRequest("POST", api.base+"/v1/purchase-receipts/"+id+"/confirm", strings.NewReader("null"))
				request.Header.Set("Authorization", "Bearer "+o.Access)
				request.Header.Set("Content-Type", "application/json")
				<-ready
				response, err := api.http.Do(request)
				if err != nil {
					return
				}
				response.Body.Close()
				statuses[i] = response.StatusCode
			})
		}
		close(ready)
		wg.Wait()
		eqList(t, []string{fmt.Sprint(statuses[0]), fmt.Sprint(statuses[1])}, "200", "200")
		bal := api.get("/v1/stock/balances?productId="+p, o).Expect(200)
		eq(t, s(t, bal, "[0].quantity"), "40.0000", "round ", round)
		eq(t, s(t, bal, "[0].averageCost"), "13.0000", "round ", round)
		prod := api.get("/v1/products/"+p, o).Expect(200)
		eq(t, s(t, prod, "averageCost"), "13.0000", "round ", round)
		// The movements chain: the second starts from the balance the first left
		movements := arr(t, api.get("/v1/products/"+p+"/movements", o).Expect(200))
		eq(t, len(movements), 2)
		last, first := movements[0], movements[1]
		eq(t, s(t, last, "balanceAfter"), "40.0000", "round ", round)
		eq(t, s(t, first, "balanceAfter"), s(t, first, "quantity"), "round ", round)
		eq(t, s(t, last, "averageCostAfter"), "13.0000", "round ", round)
		truth(t, s(t, first, "averageCostAfter") == s(t, first, "unitCost"), "the first entry sets the cost: ", jsonOf(first))
		// Each receipt made its payable
		eq(t, size(t, api.get("/v1/financial-titles?sourceType=purchase_receipt&size=50", o).Expect(200)), 2*(round+1))
	}
}

// The printed purchase order (04 §11.5): the data the web prints and sends to the supplier
func TestThePurchaseOrderPrints(t *testing.T) {
	api := start(t)
	o := api.signup("Loja A")
	sup := supplier(api, o)
	a := purchaseProduct(api, o, "A")
	id := api.create(o, "/v1/purchase-orders", purchaseOrder(sup, api.store(o), A{M{"productId": a, "quantity": "2", "unitCost": "5"}}))
	printed := api.get("/v1/purchase-orders/"+id+"/print", o).Expect(200)
	eq(t, s(t, printed, "supplier.name"), "Fornecedor")
	eq(t, s(t, printed, "order.total"), "20.00")
	eq(t, s(t, printed, "totalInWords"), "vinte reais")
	eq(t, s(t, printed, "order.items[0].description"), "Produto A")
	// Of another company: not found
	other := api.signup("Loja B")
	api.get("/v1/purchase-orders/"+id+"/print", other).Expect(404)
}
