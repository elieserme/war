"""Purchase orders and receipts (docs/04 §7, §11.1, §11.5), from e2e/purchases_test.go"""

import threading

from tests.conftest import all_of, at, numeric_cnpj, s

P, R = "/v1/purchase-orders", "/v1/purchase-receipts"
INVOICE_KEY = "35261011444777000161550010000000011000000019"


def supplier(api, session) -> str:
    body = {"personType": "company", "document": numeric_cnpj(), "name": "Fornecedor", "isSupplier": True}
    return api.create(session, "/v1/partners", body)


def purchase_product(api, session, sku: str) -> str:
    body = {
        "sku": sku,
        "name": "Produto " + sku,
        "unitId": api.unit_id(session, "UN"),
        "salePrice": "20",
        "costPrice": "5",
    }
    return api.create(session, "/v1/products", body)


def purchase_order(supplier_id: str, store: str, items: list) -> dict:
    return {"supplierId": supplier_id, "storeId": store, "items": items, "freightAmount": "10"}


def first_warehouse(api, session) -> str:
    return s(api.get("/v1/warehouses", session).expect(200), "[0].id")


def test_the_order_totals_are_computed_by_the_server(api):
    o = api.signup("Loja A")
    a, b = purchase_product(api, o, "A"), purchase_product(api, o, "B")
    store = api.store(o)
    items = [
        {"productId": a, "quantity": "3", "unitCost": "3.3333", "discountAmount": "1"},
        {"productId": b, "quantity": "2", "unitCost": "5"},
    ]
    body = purchase_order(supplier(api, o), store, items) | {"total": "1", "status": "received"}
    id_ = api.create(o, P, body)
    # 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
    order = api.get(f"{P}/{id_}", o).expect(200)
    assert s(order, "code") == "PC-000001"
    assert s(order, "status") == "draft"
    assert s(order, "warehouseId") == first_warehouse(api, o)
    assert s(order, "subtotal") == "20.00"
    assert s(order, "discountAmount") == "1.00"
    assert s(order, "total") == "29.00"
    assert all_of(at(order, "items"), "line") == ["1", "2"]
    assert s(order, "items[0].total") == "9.00"
    assert s(order, "items[0].description") == "Produto A"
    # A discount over the value of the item is refused
    over = [{"productId": a, "quantity": "1", "unitCost": "2", "discountAmount": "3"}]
    api.post(P, purchase_order(supplier(api, o), store, over), o).invalid("items[0].discountAmount")
    api.post(P, purchase_order(supplier(api, o), store, []), o).invalid("items")


def test_a_receipt_of_an_order_moves_the_stock_and_the_costs(api):
    o = api.signup("Loja A")
    sup = supplier(api, o)
    a, b = purchase_product(api, o, "A"), purchase_product(api, o, "B")
    store = api.store(o)
    items = [{"productId": a, "quantity": "10", "unitCost": "3"}, {"productId": b, "quantity": "5", "unitCost": "2"}]
    id_ = api.create(o, P, purchase_order(sup, store, items))
    # Only a sent order is received
    api.action(f"{P}/{id_}/receive", o).expect(409)
    assert s(api.action(f"{P}/{id_}/send", o).expect(200), "status") == "sent"
    one = [{"productId": a, "quantity": "1", "unitCost": "1"}]
    api.put(f"{P}/{id_}", purchase_order(sup, store, one), o).expect(409)
    receive = api.action(f"{P}/{id_}/receive", o)
    assert "/v1/purchase-receipts/" in receive.headers.get("Location", "")
    receipt = receive.expect(201)
    assert s(receipt, "code") == "REC-000001"
    assert s(receipt, "status") == "draft"
    assert len(at(receipt, "items")) == 2
    receipt_id = s(receipt, "id")
    # Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
    item = {
        "purchaseOrderItemId": s(receipt, "items[0].purchaseOrderItemId"),
        "productId": a,
        "quantity": "4",
        "unitCost": "3",
        "updateSalePrice": True,
        "newSalePrice": "25",
    }
    changed = {
        "purchaseOrderId": id_,
        "supplierId": sup,
        "warehouseId": s(receipt, "warehouseId"),
        "freightAmount": "10",
        "invoiceKey": INVOICE_KEY,
        "items": [item],
    }
    api.put(f"{R}/{receipt_id}", changed, o).expect(204)
    saved = api.get(f"{R}/{receipt_id}", o).expect(200)
    assert s(saved, "total") == "22.00"
    assert s(saved, "items[0].apportionedCosts") == "10.00"
    confirmed = api.action(f"{R}/{receipt_id}/confirm", o).expect(200)
    assert s(confirmed, "status") == "confirmed"
    assert isinstance(at(confirmed, "receivedAt"), str)
    # (12 + 10) / 4 = 5.5
    balance = api.get("/v1/stock/balances?productId=" + a, o).expect(200)
    assert s(balance, "[0].quantity") == "4.0000"
    assert s(balance, "[0].averageCost") == "5.5000"
    product = api.get("/v1/products/" + a, o).expect(200)
    assert s(product, "costPrice") == "5.5000"
    assert s(product, "salePrice") == "25.00"
    order = api.get(f"{P}/{id_}", o).expect(200)
    assert s(order, "status") == "partially_received"
    assert s(order, "items[0].receivedQuantity") == "4.0000"
    # A second receipt gets what is left, without the freight; receiving more is refused
    second = api.action(f"{P}/{id_}/receive", o).expect(201)
    assert s(second, "freightAmount") == "0.00"
    assert all_of(at(second, "items"), "quantity") == ["6.0000", "5.0000"]
    second_id = s(second, "id")
    more = second | {"items": [second["items"][0] | {"quantity": "7"}, second["items"][1]]}
    api.put(f"{R}/{second_id}", more, o).expect(204)
    api.action(f"{R}/{second_id}/confirm", o).invalid("items[0].quantity")
    api.put(f"{R}/{second_id}", second, o).expect(204)
    api.action(f"{R}/{second_id}/confirm", o).expect(200)
    assert s(api.get(f"{P}/{id_}", o).expect(200), "status") == "received"
    # Cancelling takes the goods back out and reopens the order
    assert s(api.action(f"{R}/{second_id}/cancel", o).expect(200), "status") == "cancelled"
    assert s(api.get(f"{P}/{id_}", o).expect(200), "status") == "partially_received"
    assert s(api.get("/v1/stock/balances?productId=" + b, o).expect(200), "[0].quantity") == "0.0000"
    # Several products in one call (the cards of a list in the app, 07 §8); an id that is not one is a 400
    both = api.get(f"/v1/stock/balances?productId={a}&productId={b}", o).expect(200)
    assert sorted(all_of(both, "productId")) == sorted([a, b])
    api.get(f"/v1/stock/balances?productId={a}&productId=x", o).expect(400)
    # With a confirmed receipt the order is no longer cancelled
    api.post(f"{P}/{id_}/cancel", {"reason": "Desistência"}, o).expect(409)


def test_an_invoice_is_received_once(api):
    o = api.signup("Loja A")
    body = {
        "supplierId": supplier(api, o),
        "warehouseId": first_warehouse(api, o),
        "invoiceKey": INVOICE_KEY,
        "items": [{"productId": purchase_product(api, o, "A"), "quantity": "1", "unitCost": "2"}],
    }
    id_ = api.create(o, R, body)
    api.post(R, body, o).expect(409)
    api.post(R, body | {"invoiceKey": "123"}, o).invalid("invoiceKey")
    # Once cancelled, the invoice may be received again
    api.action(f"{R}/{id_}/cancel", o).expect(200)
    api.create(o, R, body)


def test_a_confirmed_receipt_makes_the_payable(api):
    o = api.signup("Loja A")
    sup = supplier(api, o)
    term = s(api.get("/v1/payment-terms?name=30/60", o).expect(200), "[0].id")
    body = {
        "supplierId": sup,
        "warehouseId": first_warehouse(api, o),
        "invoiceNumber": "123",
        "invoiceDate": "2026-10-01",
        "paymentTermId": term,
        "freightAmount": "0.01",
        "items": [{"productId": purchase_product(api, o, "A"), "quantity": "10", "unitCost": "10"}],
    }
    id_ = api.create(o, R, body)
    api.action(f"{R}/{id_}/confirm", o).expect(200)
    title = at(api.get("/v1/financial-titles?sourceType=purchase_receipt", o).expect(200), "[0]")
    assert s(title, "kind") == "payable"
    assert s(title, "partnerId") == sup
    assert s(title, "totalAmount") == "100.01"
    assert s(title, "documentNumber") == "123"
    assert s(title, "description") == "Compra REC-000001 (NF 123)"
    assert all_of(at(title, "installments"), "amount") == ["50.01", "50.00"]
    assert all_of(at(title, "installments"), "dueDate") == ["2026-10-31", "2026-11-30"]
    # A title of a document is changed through it
    api.delete("/v1/financial-titles/" + s(title, "id"), o).problem(409, "source_document")
    # Paid in part, the receipt is only cancelled after reversing the settlement
    installment = s(api.get("/v1/financial-installments?sourceType=purchase_receipt", o).expect(200), "[0].id")
    bank = api.create(o, "/v1/financial-accounts", {"name": "Banco", "kind": "checking"})
    path = f"/v1/financial-installments/{installment}/settle"
    assert s(api.post(path, {"accountId": bank, "amount": "10"}, o).expect(200), "status") == "partial"
    api.action(f"{R}/{id_}/cancel", o).problem(409, "title_has_settlements")
    transaction = s(api.get("/v1/financial-transactions?accountId=" + bank, o).expect(200), "[0].id")
    api.action(f"/v1/financial-transactions/{transaction}/reverse", o).expect(200)
    api.action(f"{R}/{id_}/cancel", o).expect(200)
    titles = api.get("/v1/financial-titles?sourceType=purchase_receipt", o).expect(200)
    assert s(titles, "[0].status") == "cancelled"


def test_an_order_is_cancelled_with_a_reason(api):
    o = api.signup("Loja A")
    items = [{"productId": purchase_product(api, o, "A"), "quantity": "1", "unitCost": "1"}]
    id_ = api.create(o, P, purchase_order(supplier(api, o), api.store(o), items))
    api.post(f"{P}/{id_}/cancel", {}, o).invalid("reason")
    cancelled = api.post(f"{P}/{id_}/cancel", {"reason": "Fornecedor sem estoque"}, o).expect(200)
    assert s(cancelled, "status") == "cancelled"
    assert s(cancelled, "cancelReason") == "Fornecedor sem estoque"
    api.action(f"{P}/{id_}/send", o).expect(409)
    api.delete(f"{P}/{id_}", o).expect(409)


def test_the_supplier_must_be_one(api):
    o = api.signup("Loja A")
    customer = api.create(o, "/v1/partners", {"personType": "individual", "name": "Maria", "isCustomer": True})
    items = [{"productId": purchase_product(api, o, "A"), "quantity": "1", "unitCost": "1"}]
    api.post(P, purchase_order(customer, api.store(o), items), o).invalid("supplierId")


def test_purchases_need_their_permissions(api):
    o = api.signup("Loja A")
    keeper = api.member(o, "stock_keeper")
    seller = api.member(o, "seller")
    items = [{"productId": purchase_product(api, o, "A"), "quantity": "1", "unitCost": "1"}]
    id_ = api.create(keeper, P, purchase_order(supplier(api, o), api.store(o), items))
    # The stock keeper orders but does not approve
    api.action(f"{P}/{id_}/send", keeper).expect(403)
    api.get(P, seller).expect(403)


def test_parallel_receipts_keep_the_average_cost(committed_api):
    """Receipts of the same product confirmed at once end as if confirmed one after the other
    (docs/09 §5.1)"""
    api = committed_api
    o = api.signup("Loja A")
    sup, warehouse = supplier(api, o), first_warehouse(api, o)
    for round_ in range(3):
        p = purchase_product(api, o, f"P{round_}")
        # 10 × 10.00 and 30 × 14.00: (100 + 420) / 40 = 13.0000 in either order
        receipts = [
            api.create(o, R, {"supplierId": sup, "warehouseId": warehouse, "items": [item | {"productId": p}]})
            for item in ({"quantity": "10", "unitCost": "10.00"}, {"quantity": "30", "unitCost": "14.00"})
        ]
        statuses = [0, 0]
        barrier = threading.Barrier(2)

        def confirm(i, id_, barrier=barrier, statuses=statuses):
            from django.db import connections

            from tests.conftest import Api

            try:
                mine = Api(api.capture)
                barrier.wait()
                statuses[i] = mine.action(f"{R}/{id_}/confirm", o).status
            finally:
                connections.close_all()

        threads = [threading.Thread(target=confirm, args=(i, id_)) for i, id_ in enumerate(receipts)]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        assert statuses == [200, 200]
        balance = api.get("/v1/stock/balances?productId=" + p, o).expect(200)
        assert s(balance, "[0].quantity") == "40.0000"
        assert s(balance, "[0].averageCost") == "13.0000"
        assert s(api.get("/v1/products/" + p, o).expect(200), "averageCost") == "13.0000"
        # The movements chain: the second starts from the balance the first left
        last, first = api.get(f"/v1/products/{p}/movements", o).expect(200)
        assert s(last, "balanceAfter") == "40.0000"
        assert s(first, "balanceAfter") == s(first, "quantity")
        assert s(last, "averageCostAfter") == "13.0000"
        assert s(first, "averageCostAfter") == s(first, "unitCost")
        titles = api.get("/v1/financial-titles?sourceType=purchase_receipt&size=50", o).expect(200)
        assert len(titles) == 2 * (round_ + 1)
