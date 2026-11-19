"""Sales, their stock and money, and the cash sessions (docs/04 §8, §11.1, §11.3, §11.6), from
e2e/sales_test.go"""

import threading

from sales.printing import in_words
from sales.tasks import expire_quotes
from tests.conftest import all_of, at, s, uuid_v7

S = "/v1/sales-orders"


def stocked(api, owner, sku: str, price: str) -> str:
    """A product with 10 in the default warehouse at cost 4"""
    id_ = api.create(
        owner,
        "/v1/products",
        {"sku": sku, "name": "Produto " + sku, "unitId": api.unit_id(owner, "UN"), "salePrice": price},
    )
    warehouse = s(api.get("/v1/warehouses?isDefault=true", owner).expect(200), "[0].id")
    items = [{"productId": id_, "quantity": "10", "unitCost": "4"}]
    api.post("/v1/stock/adjustments", {"warehouseId": warehouse, "reason": "initial", "items": items}, owner).expect(
        201
    )
    return id_


def method_id(api, session, kind: str) -> str:
    return s(api.get("/v1/payment-methods?kind=" + kind, session).expect(200), "[0].id")


def cash_account(api, session) -> str:
    return s(api.get("/v1/payment-methods?kind=cash", session).expect(200), "[0].financialAccountId")


def open_cash(api, session, opening: str) -> str:
    body = {"storeId": api.store(session), "financialAccountId": cash_account(api, session), "openingAmount": opening}
    return s(api.post("/v1/cash-sessions/open", body, session).expect(201), "id")


def sale_body(api, session, items: list) -> dict:
    """A sale of the first store with these items, to add fields to"""
    return {"storeId": api.store(session), "items": items}


def available(api, owner, product: str) -> str:
    return s(api.get("/v1/stock/balances?productId=" + product, owner).expect(200), "[0].available")


def account_balance(api, owner, account: str) -> str:
    return s(api.get("/v1/financial-accounts/" + account, owner).expect(200), "currentBalance")


def test_amounts_are_written_in_words():
    from decimal import Decimal

    for value, want in {
        "180.35": "cento e oitenta reais e trinta e cinco centavos",
        "1": "um real",
        "0.01": "um centavo",
        "0": "zero reais",
        "1000000": "um milhão de reais",
        "1000100": "um milhão e cem reais",
        "2345.67": "dois mil, trezentos e quarenta e cinco reais e sessenta e sete centavos",
        "1200": "mil e duzentos reais",
    }.items():
        assert in_words(Decimal(value)) == want, value


def test_a_quick_sale_takes_the_stock_and_the_money(api):
    o = api.signup("Loja A")
    a, b = stocked(api, o, "A", "19.90"), stocked(api, o, "B", "149")
    items = [{"productId": a, "quantity": "2"}, {"productId": b, "quantity": "1", "discountPercent": "5"}]
    body = sale_body(api, o, items) | {"channel": "mobile", "complete": True}
    body["payments"] = [
        {"paymentMethodId": method_id(api, o, "pix"), "amount": "100.00"},
        {"paymentMethodId": method_id(api, o, "cash"), "amount": "81.35", "receivedAmount": "100"},
    ]
    # Cash needs the operator's open session
    api.post(S, body, o).problem(409, "cash_session_required")
    session = open_cash(api, o, "50")
    # 2 × 19.90 + 149 − 7.45 = 181.35
    id_ = api.create(o, S, body)
    sale = api.get(f"{S}/{id_}", o).expect(200)
    assert s(sale, "code") == "PV-000001"
    assert s(sale, "status") == "completed"
    assert s(sale, "subtotal") == "188.80"
    assert s(sale, "discountAmount") == "7.45"
    assert s(sale, "total") == "181.35"
    assert s(sale, "changeAmount") == "18.65"
    assert s(sale, "totalCost") == "12.00"
    assert s(sale, "cashSessionId") == session
    assert s(sale, "items[0].unitCost") == "4.0000"
    assert "complete" not in sale
    assert available(api, o, a) == "8.0000"
    # Each payment is a receivable already paid in its account
    installments = api.get("/v1/financial-installments?sourceType=sales_order", o).expect(200)
    assert all_of(installments, "status") == ["paid", "paid"]
    summary = api.get(f"/v1/cash-sessions/{session}/summary", o).expect(200)
    assert s(summary, "cashSales") == "81.35"
    assert s(summary, "expected") == "131.35"
    assert all_of(at(summary, "methods"), "kind") == ["cash", "pix"]


def test_the_general_discount_is_apportioned_and_limited(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    a, b = stocked(api, o, "A", "10"), stocked(api, o, "B", "30")
    body = sale_body(api, o, [{"productId": a, "quantity": "1"}, {"productId": b, "quantity": "1"}])
    body["generalDiscountAmount"] = "3.33"
    calculated = api.post(f"{S}/calculate", body, o).expect(200)
    assert s(calculated, "total") == "36.67"
    assert all_of(at(calculated, "items"), "apportionedDiscount") == ["0.83", "2.50"]
    assert all_of(at(calculated, "items"), "unitCode") == ["UN", "UN"]
    # Above 10% needs sales.discount_override
    body["generalDiscountAmount"] = "5"
    api.post(S, body, seller).problem(403, "discount_requires_approval")
    id_ = api.create(o, S, body)
    assert s(api.get(f"{S}/{id_}", o).expect(200), "approvedDiscountBy") == o.user_id


def test_a_confirmed_sale_reserves_the_stock(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "10")
    id_ = api.create(o, S, sale_body(api, o, [{"productId": a, "quantity": "4"}]))
    quote = api.action(f"{S}/{id_}/quote", o).expect(200)
    assert s(quote, "status") == "quote"
    assert isinstance(at(quote, "validUntil"), str)
    assert s(api.action(f"{S}/{id_}/confirm", o).expect(200), "status") == "confirmed"
    assert available(api, o, a) == "6.0000"
    # Changing the items moves the reservation; more than available is refused
    api.put(f"{S}/{id_}", sale_body(api, o, [{"productId": a, "quantity": "11"}]), o).problem(409, "insufficient_stock")
    api.put(f"{S}/{id_}", sale_body(api, o, [{"productId": a, "quantity": "7"}]), o).expect(204)
    assert available(api, o, a) == "3.0000"
    assert s(api.post(f"{S}/{id_}/cancel", {"reason": "Desistiu"}, o).expect(200), "status") == "cancelled"
    assert available(api, o, a) == "10.0000"
    api.action(f"{S}/{id_}/confirm", o).expect(409)


def test_store_credit_makes_an_open_receivable(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "100")
    body = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {"complete": True}
    body["payments"] = [{"paymentMethodId": method_id(api, o, "store_credit"), "amount": "100", "installments": 3}]
    api.post(S, body, o).invalid("customerId")
    customer = api.create(o, "/v1/partners", {"personType": "individual", "name": "Maria"})
    body["customerId"] = customer
    id_ = api.create(o, S, body)
    assert s(api.get(f"{S}/{id_}", o).expect(200), "customerName") == "Maria"
    installments = api.get("/v1/financial-installments?partnerId=" + customer, o).expect(200)
    assert all_of(installments, "amount") == ["33.34", "33.33", "33.33"]
    assert all_of(installments, "status") == ["open", "open", "open"]
    # Once a part is paid, the sale is only cancelled after reversing it
    first = s(installments, "[0].id")
    api.post(f"/v1/financial-installments/{first}/settle", {"accountId": cash_account(api, o)}, o).expect(200)
    api.post(f"{S}/{id_}/cancel", {"reason": "Devolução"}, o).problem(409, "title_has_settlements")


def test_cancelling_a_completed_sale_undoes_it(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "50")
    open_cash(api, o, "0")
    body = sale_body(api, o, [{"productId": a, "quantity": "2"}]) | {"complete": True}
    body["payments"] = [{"paymentMethodId": method_id(api, o, "cash"), "amount": "100"}]
    id_ = api.create(o, S, body)
    account = cash_account(api, o)
    assert account_balance(api, o, account) == "100.00"
    cancelled = api.post(f"{S}/{id_}/cancel", {"reason": "Devolução"}, o).expect(200)
    assert s(cancelled, "status") == "cancelled"
    assert s(cancelled, "cancelReason") == "Devolução"
    assert available(api, o, a) == "10.0000"
    assert account_balance(api, o, account) == "0.00"
    assert all_of(api.get("/v1/financial-titles?sourceType=sales_order", o).expect(200), "status") == ["cancelled"]
    reasons = all_of(api.get("/v1/stock/movements?sourceId=" + id_, o).expect(200), "reason")
    assert reasons == ["sale_return", "sale"]


def test_a_sale_is_completed_by_its_action(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "25")
    id_ = api.create(o, S, sale_body(api, o, [{"productId": a, "quantity": "2"}]))
    api.action(f"{S}/{id_}/confirm", o).expect(200)
    pix = method_id(api, o, "pix")
    path = f"{S}/{id_}/complete"
    api.post(path, {"payments": [{"paymentMethodId": pix, "amount": "49"}]}, o).invalid("payments")
    api.post(path, {}, o).invalid("payments")
    completed = api.post(path, {"payments": [{"paymentMethodId": pix, "amount": "50"}]}, o).expect(200)
    assert s(completed, "status") == "completed"
    assert s(completed, "paidAmount") == "50.00"
    assert len(at(completed, "payments")) == 1
    # The reservation became the exit
    balances = api.get("/v1/stock/balances?productId=" + a, o).expect(200)
    assert s(balances, "[0].quantity") == "8.0000"
    assert s(balances, "[0].available") == "8.0000"
    api.action(path, o).problem(409, "invalid_status")
    api.delete(f"{S}/{id_}", o).problem(409, "invalid_status")


def test_the_cash_is_closed_with_the_difference(api):
    o = api.signup("Loja A")
    sl = api.member(o, "seller")
    a = stocked(api, o, "A", "30")
    session = open_cash(api, sl, "100")
    store = api.store(sl)
    again = {"storeId": store, "financialAccountId": cash_account(api, sl)}
    api.post("/v1/cash-sessions/open", again, sl).problem(409, "cash_session_open")
    assert s(api.get("/v1/cash-sessions/current?storeId=" + store, sl).expect(200), "id") == session
    body = sale_body(api, sl, [{"productId": a, "quantity": "1"}]) | {"complete": True}
    body["payments"] = [{"paymentMethodId": method_id(api, sl, "cash"), "amount": "30", "receivedAmount": "50"}]
    api.create(sl, S, body)
    c = f"/v1/cash-sessions/{session}"
    supply = api.post(c + "/supply", {"amount": "20", "description": "Troco"}, sl).expect(200)
    assert s(supply, "kind") == "cash_supply"
    assert s(supply, "description") == "Suprimento: Troco"
    withdrawal = api.post(c + "/withdrawal", {"amount": "40"}, sl).expect(200)
    assert s(withdrawal, "kind") == "cash_withdrawal"
    assert s(withdrawal, "description") == "Sangria"
    # 100 + 30 + 20 − 40 = 110; counted 108
    closed = api.post(c + "/close", {"closingAmountDeclared": "108"}, sl).expect(200)
    assert s(closed, "status") == "closed"
    assert s(closed, "closingAmountExpected") == "110.00"
    assert s(closed, "difference") == "-2.00"
    assert s(closed, "closingSummary[0].amount") == "30.00"
    query = f"/v1/financial-transactions?cashSessionId={session}&kind=cash_closing_adjustment"
    assert all_of(api.get(query, o).expect(200), "direction") == ["debit"]
    api.get("/v1/cash-sessions/current?storeId=" + store, sl).expect(404)
    api.post(c + "/close", {"closingAmountDeclared": "1"}, sl).problem(409, "invalid_status")
    # The owner sees every session; another operator only theirs
    assert all_of(api.get("/v1/cash-sessions", o).expect(200), "id") == [session]
    other = api.member(o, "seller")
    assert api.get("/v1/cash-sessions", other).expect(200) == []
    api.get(c, other).expect(404)


def test_a_seller_sees_only_their_sales(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    a = stocked(api, o, "A", "10")
    mine = api.create(seller, S, sale_body(api, seller, [{"productId": a, "quantity": "1"}]))
    others = api.create(o, S, sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    assert all_of(api.get(S, seller).expect(200), "id") == [mine]
    api.get(f"{S}/{others}", seller).expect(404)
    api.action(f"{S}/{others}/quote", seller).expect(404)
    assert at(api.get(f"{S}/{mine}", seller).expect(200), "totalCost") is None
    assert len(api.get(S, o).expect(200)) == 2


def test_a_sale_is_duplicated_and_printed(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "90.25")
    id_ = api.create(o, S, sale_body(api, o, [{"productId": a, "quantity": "2", "unitPrice": "90"}]))
    duplicate = api.action(f"{S}/{id_}/duplicate", o)
    assert "/v1/sales-orders/" in duplicate.headers.get("Location", "")
    copied = duplicate.expect(201)
    assert s(copied, "status") == "draft"
    assert s(copied, "code") == "PV-000002"
    copy = s(copied, "id")
    assert s(api.get(f"{S}/{copy}", o).expect(200), "items[0].unitPrice") == "90.25"
    printed = api.get(f"{S}/{copy}/print", o).expect(200)
    assert s(printed, "company.document") == o.company_id
    assert s(printed, "customer.name") == "Consumidor final"
    assert s(printed, "totalInWords") == "cento e oitenta reais e cinquenta centavos"
    assert s(printed, "order.code") == "PV-000002"
    api.get(f"{S}/{uuid_v7()}/print", o).expect(404)


def test_a_card_fee_is_an_expense(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "200")
    card = method_id(api, o, "credit_card")
    method = api.get("/v1/payment-methods/" + card, o).expect(200)
    method["feePercent"] = "3.5"
    api.put("/v1/payment-methods/" + card, method, o).expect(204)
    body = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {"complete": True}
    body["payments"] = [{"paymentMethodId": card, "amount": "200", "installments": 3}]
    id_ = api.create(o, S, body)
    account = s(method, "financialAccountId")
    transactions = api.get("/v1/financial-transactions?accountId=" + account, o).expect(200)
    assert all_of(transactions, "kind") == ["fee", "settlement"]
    assert s(transactions, "[0].amount") == "7.00"
    assert account_balance(api, o, account) == "193.00"
    titles = api.get(f"/v1/financial-titles?sourceType=sales_order&sourceId={id_}", o).expect(200)
    assert s(titles, "[0].installments[0].feeAmount") == "7.00"
    # Cancelling reverses the settlement and the fee
    api.post(f"{S}/{id_}/cancel", {"reason": "Erro"}, o).expect(200)
    assert account_balance(api, o, account) == "0.00"


def test_a_quote_past_its_validity_expires(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "10")
    body = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {"status": "quote", "issueDate": "2026-01-01"}
    id_ = api.create(o, S, body)
    quote = api.get(f"{S}/{id_}", o).expect(200)
    assert s(quote, "status") == "quote"
    assert s(quote, "validUntil") == "2026-01-16"
    api.action(f"{S}/{id_}/confirm", o).problem(409, "quote_expired")
    assert expire_quotes() >= 1
    assert s(api.get(f"{S}/{id_}", o).expect(200), "status") == "expired"
    assert s(api.post(f"{S}/{id_}/cancel", {"reason": "Venceu"}, o).expect(200), "status") == "cancelled"


def test_parallel_sales_get_gapless_numbers(committed_api):
    api = committed_api
    o = api.signup("Loja A")
    products = [stocked(api, o, "A", "10"), stocked(api, o, "B", "10")]
    pix = method_id(api, o, "pix")
    store = api.store(o)
    statuses = [0] * 20
    barrier = threading.Barrier(len(statuses))

    def sell(n):
        from django.db import connections

        from tests.conftest import Api

        body = {
            "storeId": store,
            "complete": True,
            "items": [{"productId": products[n % 2], "quantity": "1"}],
            "payments": [{"paymentMethodId": pix, "amount": "10.00"}],
        }
        try:
            mine = Api(api.capture)
            barrier.wait()
            statuses[n] = mine.post(S, body, o).status
        finally:
            connections.close_all()

    threads = [threading.Thread(target=sell, args=(n,)) for n in range(len(statuses))]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert statuses == [201] * 20, statuses
    numbers = all_of(api.get(f"{S}?size=50&sort=number", o).expect(200), "number")
    assert numbers == [str(n) for n in range(1, 21)]
    for p in products:
        assert available(api, o, p) == "0.0000"
