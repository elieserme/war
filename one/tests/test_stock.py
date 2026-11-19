"""Warehouses, balances, movements, adjustments, transfers and inventory counts (docs/04 §6, §11.2),
from e2e/stock_test.go"""

import threading

from core.text import sao_paulo_today
from tests.conftest import all_of, at, find, json_of, s, uuid_v7


def stock_product(api, session, sku: str) -> str:
    return api.create(
        session,
        "/v1/products",
        {
            "sku": sku,
            "name": "Produto " + sku,
            "unitId": api.unit_id(session, "UN"),
            "salePrice": "20",
            "costPrice": "5",
            "minStock": "3",
        },
    )


def default_warehouse(api, session) -> str:
    warehouses = api.get("/v1/warehouses?isDefault=true", session).expect(200)
    assert len(warehouses) == 1
    return s(warehouses, "[0].id")


def adjust(api, session, warehouse: str, reason: str, item: dict):
    body = {"warehouseId": warehouse, "reason": reason, "items": [item]}
    return api.post("/v1/stock/adjustments", body, session).expect(201)


def balance(api, session, query: str):
    return api.get("/v1/stock/balances?" + query, session).expect(200)


def test_a_new_store_gets_its_default_warehouse(api):
    o = api.signup("Loja A")
    store = api.create(o, "/v1/stores", {"name": "Filial"})
    warehouses = api.get("/v1/warehouses?storeId=" + store, o).expect(200)
    assert all_of(warehouses, "code") == ["D02"]
    assert at(warehouses, "[0].isDefault") is True
    warehouse = s(warehouses, "[0].id")
    # The default is changed by setting another one, and is not deleted
    other = api.create(o, "/v1/warehouses", {"storeId": store, "code": "d03", "name": "Fundos", "isDefault": True})
    assert at(api.get("/v1/warehouses/" + warehouse, o).expect(200), "isDefault") is False
    created = api.get("/v1/warehouses/" + other, o).expect(200)
    assert s(created, "code") == "D03"
    assert at(created, "isDefault") is True
    api.delete("/v1/warehouses/" + other, o).problem(409, "default_warehouse")
    # A warehouse with stock is not deleted
    p = stock_product(api, o, "P1")
    adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "2"})
    api.delete("/v1/warehouses/" + warehouse, o).problem(409, "warehouse_not_empty")


def test_entries_keep_the_weighted_average_cost(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    p = stock_product(api, o, "P1")
    adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "10", "unitCost": "4"})
    adjust(api, o, warehouse, "adjustment", {"productId": p, "direction": "in", "quantity": "30", "unitCost": "8"})
    # (10 × 4 + 30 × 8) / 40 = 7
    balances = balance(api, o, "productId=" + p)
    assert s(balances, "[0].quantity") == "40.0000"
    assert s(balances, "[0].averageCost") == "7.0000"
    assert s(api.get("/v1/products/" + p, o).expect(200), "averageCost") == "7.0000"
    # Exits take the average cost and keep it
    adjust(api, o, warehouse, "loss", {"productId": p, "quantity": "5"})
    reply = api.get(f"/v1/products/{p}/movements", o)
    assert reply.headers.get("X-Total-Count") == "3"
    movements = reply.expect(200)
    assert s(movements, "[0].reason") == "loss"
    assert s(movements, "[0].direction") == "out"
    assert s(movements, "[0].unitCost") == "7.0000"
    assert s(movements, "[0].totalCost") == "35.00"
    assert s(movements, "[0].balanceAfter") == "35.0000"
    assert s(movements, "[0].averageCostAfter") == "7.0000"
    assert s(movements, "[0].sku") == "P1"
    # newQuantity moves the difference
    adjust(api, o, warehouse, "adjustment", {"productId": p, "newQuantity": "32"})
    stock = api.get(f"/v1/products/{p}/stock", o).expect(200)
    assert s(stock, "[0].quantity") == "32.0000"
    assert s(stock, "[0].available") == "32.0000"
    assert s(stock, "[0].warehouseCode") == "D01"
    # The averageCost of the product is in its history
    assert all_of(api.get(f"/v1/products/{p}/revisions", o).expect(200), "type")[:2] == ["create", "update"]
    api.get(f"/v1/products/{uuid_v7()}/stock", o).problem(404, "not_found")
    api.get("/v1/stock/movements?dateFrom=ontem", o).problem(400, "bad_request")
    today = sao_paulo_today().isoformat()
    query = f"/v1/stock/movements?productId={p}&dateFrom=2020-01-01&dateTo={today}"
    assert len(api.get(query, o).expect(200)) == 4


def test_an_exit_needs_stock(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    p = stock_product(api, o, "P1")
    adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "2"})
    a = "/v1/stock/adjustments"
    problem = api.post(
        a, {"warehouseId": warehouse, "reason": "loss", "items": [{"productId": p, "quantity": "3"}]}, o
    ).problem(409, "insufficient_stock")
    assert at(problem, "errors")["items[0]"] == ["P1: disponível 2, necessário 3."]
    # loss only goes out
    api.post(
        a,
        {"warehouseId": warehouse, "reason": "loss", "items": [{"productId": p, "direction": "in", "quantity": "1"}]},
        o,
    ).invalid("items[0].direction")
    api.post(a, {"warehouseId": warehouse, "reason": "adjustment", "items": [{"productId": p}]}, o).invalid("items[0]")
    api.post(a, {"warehouseId": warehouse, "reason": "sale", "items": []}, o).expect(422)
    api.post(
        a, {"warehouseId": uuid_v7(), "reason": "initial", "items": [{"productId": p, "quantity": "1"}]}, o
    ).invalid("warehouseId")
    assert s(balance(api, o, "productId=" + p), "[0].quantity") == "2.0000"


def test_concurrent_exits_never_take_the_balance_below_zero(committed_api):
    api = committed_api
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    p = stock_product(api, o, "P1")
    adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "10"})
    body = {"warehouseId": warehouse, "reason": "internal_use", "items": [{"productId": p, "quantity": "1"}]}
    statuses = [0] * 20
    barrier = threading.Barrier(len(statuses))

    def exit_one(i):
        from django.db import connections

        from tests.conftest import Api

        try:
            mine = Api(api.capture)
            barrier.wait()
            statuses[i] = mine.post("/v1/stock/adjustments", body, o).status
        finally:
            connections.close_all()

    threads = [threading.Thread(target=exit_one, args=(i,)) for i in range(len(statuses))]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    assert statuses.count(201) == 10 and statuses.count(409) == 10, statuses
    assert s(balance(api, o, "productId=" + p), "[0].quantity") == "0.0000"


def test_a_manual_movement_is_reversed_once(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    p = stock_product(api, o, "P1")
    adjustment = adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "4", "unitCost": "2"})
    assert len(at(adjustment, "movements")) == 1
    assert s(adjustment, "movements[0].sourceId") == s(adjustment, "id")
    movement = s(adjustment, "movements[0].id")
    reversal = api.action(f"/v1/stock/movements/{movement}/reverse", o).expect(200)
    assert s(reversal, "reason") == "reversal"
    assert s(reversal, "direction") == "out"
    assert s(reversal, "reversalOf") == movement
    api.action(f"/v1/stock/movements/{movement}/reverse", o).problem(409, "already_reversed")
    api.action(f"/v1/stock/movements/{s(reversal, 'id')}/reverse", o).problem(409, "not_reversible")
    api.action(f"/v1/stock/movements/{uuid_v7()}/reverse", o).problem(404, "not_found")
    assert s(balance(api, o, "productId=" + p), "[0].quantity") == "0.0000"


def test_low_stock_compares_to_the_minimum(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    low, enough, none = stock_product(api, o, "P1"), stock_product(api, o, "P2"), stock_product(api, o, "P3")
    adjust(api, o, warehouse, "initial", {"productId": low, "quantity": "2"})
    adjust(api, o, warehouse, "initial", {"productId": enough, "quantity": "5"})
    assert sorted(all_of(api.get("/v1/products?lowStock=true", o).expect(200), "id")) == sorted([low, none])
    store = s(api.get("/v1/stores", o).expect(200), "[0].id")
    other = api.create(o, "/v1/stores", {"name": "Filial"})
    assert len(api.get("/v1/products?lowStock=true&storeId=" + store, o).expect(200)) == 2
    assert len(api.get("/v1/products?lowStock=true&storeId=" + other, o).expect(200)) == 3
    assert all_of(balance(api, o, "belowMin=true"), "productId") == [low]
    assert all_of(balance(api, o, "q=p2"), "productId") == [enough]
    assert all_of(balance(api, o, "storeId=" + other), "productId") == []


def test_the_cost_of_the_stock_is_only_for_who_may_see_it(api):
    o = api.signup("Loja A")
    sl = api.member(o, "seller")
    warehouse = default_warehouse(api, o)
    p = stock_product(api, o, "P1")
    adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "2", "unitCost": "3"})
    balances = api.get("/v1/stock/balances", sl).expect(200)
    assert s(balances, "[0].quantity") == "2.0000"
    assert at(balances, "[0].averageCost") is None, json_of(balances)
    movements = api.get("/v1/stock/movements", sl).expect(200)
    assert at(movements, "[0].unitCost") is None and at(movements, "[0].totalCost") is None
    body = {"warehouseId": warehouse, "reason": "initial", "items": [{"productId": p, "quantity": "1"}]}
    api.post("/v1/stock/adjustments", body, sl).expect(403)
    api.get("/v1/stock/transfers", sl).expect(403)
    api.get("/v1/inventory-counts", sl).expect(403)


def test_a_transfer_moves_the_stock_at_the_origin_cost(api):
    o = api.signup("Loja A")
    origin = default_warehouse(api, o)
    store = s(api.get("/v1/stores", o).expect(200), "[0].id")
    target = api.create(o, "/v1/warehouses", {"storeId": store, "code": "D02", "name": "Vitrine"})
    p = stock_product(api, o, "P1")
    adjust(api, o, origin, "initial", {"productId": p, "quantity": "10", "unitCost": "6"})
    t = "/v1/stock/transfers"
    transfer = api.create(
        o, t, {"fromWarehouseId": origin, "toWarehouseId": target, "items": [{"productId": p, "quantity": "4"}]}
    )
    draft = api.get(f"{t}/{transfer}", o).expect(200)
    assert s(draft, "code") == "TRF-000001"
    assert s(draft, "status") == "draft"
    assert s(draft, "items[0].quantity") == "4.0000"
    # The API keeps the number and the status
    draft |= {"status": "completed", "code": "X", "notes": "Vitrine nova"}
    api.put(f"{t}/{transfer}", draft, o).expect(204)
    kept = api.get(f"{t}/{transfer}", o).expect(200)
    assert s(kept, "code") + " " + s(kept, "status") == "TRF-000001 draft"
    done = api.action(f"{t}/{transfer}/complete", o).expect(200)
    assert s(done, "status") == "completed"
    assert isinstance(at(done, "completedAt"), str)
    arrived = balance(api, o, f"productId={p}&warehouseId={target}")
    assert s(arrived, "[0].quantity") == "4.0000"
    assert s(arrived, "[0].averageCost") == "6.0000"
    assert s(balance(api, o, f"productId={p}&warehouseId={origin}"), "[0].quantity") == "6.0000"
    reasons = all_of(api.get("/v1/stock/movements?sourceId=" + transfer, o).expect(200), "reason")
    assert sorted(reasons) == ["transfer_in", "transfer_out"]
    # Done is done
    api.action(f"{t}/{transfer}/cancel", o).problem(409, "invalid_status")
    api.action(f"{t}/{transfer}/complete", o).problem(409, "invalid_status")
    api.delete(f"{t}/{transfer}", o).problem(409, "invalid_status")
    api.post(
        t, {"fromWarehouseId": origin, "toWarehouseId": origin, "items": [{"productId": p, "quantity": "1"}]}, o
    ).invalid("toWarehouseId")
    api.post(t, {"fromWarehouseId": origin, "toWarehouseId": target, "items": []}, o).invalid("items")
    twice = [{"productId": p, "quantity": "1"}, {"productId": p, "quantity": "2"}]
    api.post(t, {"fromWarehouseId": origin, "toWarehouseId": target, "items": twice}, o).invalid("items[1].productId")
    # More than the origin has
    second = api.create(
        o, t, {"fromWarehouseId": origin, "toWarehouseId": target, "items": [{"productId": p, "quantity": "7"}]}
    )
    assert s(api.get(f"{t}/{second}", o).expect(200), "code") == "TRF-000002"
    api.action(f"{t}/{second}/complete", o).problem(409, "insufficient_stock")
    assert s(api.action(f"{t}/{second}/cancel", o).expect(200), "status") == "cancelled"


def test_an_inventory_count_adjusts_the_differences(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    more, less, same = stock_product(api, o, "P1"), stock_product(api, o, "P2"), stock_product(api, o, "P3")
    for p in (more, less, same):
        adjust(api, o, warehouse, "initial", {"productId": p, "quantity": "5"})
    c = "/v1/inventory-counts"
    count = api.create(o, c, {"warehouseId": warehouse, "scope": "full"})
    opened = api.get(f"{c}/{count}", o).expect(200)
    assert s(opened, "code") + " " + s(opened, "status") == "INV-000001 open"
    started = api.action(f"{c}/{count}/start", o).expect(200)
    assert s(started, "status") == "counting"
    assert len(at(started, "items")) == 3
    assert s(find(at(started, "items"), "productId", more), "expectedQuantity") == "5.0000"
    assert at(find(at(started, "items"), "productId", more), "difference") is None
    counted = api.put(
        f"{c}/{count}/items",
        {
            "items": [
                {"productId": more, "countedQuantity": "7"},
                {"productId": less, "countedQuantity": "1"},
                {"productId": same, "countedQuantity": "5"},
            ]
        },
        o,
    ).expect(200)
    assert s(find(at(counted, "items"), "productId", less), "difference") == "-4.0000"
    assert s(find(at(counted, "items"), "productId", less), "countedBy") == o.user_id
    # Counted is not changed by a PUT of the count
    api.put(f"{c}/{count}", {"warehouseId": warehouse}, o).problem(409, "invalid_status")
    assert s(api.action(f"{c}/{count}/close", o).expect(200), "status") == "closed"
    assert s(balance(api, o, "productId=" + more), "[0].quantity") == "7.0000"
    assert s(balance(api, o, "productId=" + less), "[0].quantity") == "1.0000"
    reasons = all_of(api.get("/v1/stock/movements?sourceId=" + count, o).expect(200), "reason")
    assert reasons == ["inventory", "inventory"]
    api.action(f"{c}/{count}/cancel", o).problem(409, "invalid_status")


def test_an_inventory_count_takes_its_products(api):
    o = api.signup("Loja A")
    warehouse = default_warehouse(api, o)
    parts = api.create(o, "/v1/product-categories", {"name": "Peças"})
    filters = api.create(o, "/v1/product-categories", {"name": "Filtros", "parentId": parts})
    inside = stock_product(api, o, "P1")
    body = api.get("/v1/products/" + inside, o).expect(200)
    body["categoryId"] = filters
    api.put("/v1/products/" + inside, body, o).expect(204)
    outside = stock_product(api, o, "P2")
    c = "/v1/inventory-counts"
    api.post(c, {"warehouseId": warehouse, "scope": "category"}, o).invalid("categoryId")
    api.post(c, {"warehouseId": warehouse, "scope": "selected"}, o).invalid("items")
    api.post(c, {"warehouseId": warehouse, "items": [{"productId": inside}]}, o).invalid("items")
    by_category = api.create(o, c, {"warehouseId": warehouse, "scope": "category", "categoryId": parts})
    started = api.action(f"{c}/{by_category}/start", o).expect(200)
    assert all_of(at(started, "items"), "productId") == [inside]
    assert s(started, "items[0].expectedQuantity") == "0.0000"
    # A product found on the shelf joins the count
    counted = api.put(
        f"{c}/{by_category}/items", {"items": [{"productId": outside, "countedQuantity": "2"}]}, o
    ).expect(200)
    assert len(at(counted, "items")) == 2
    api.action(f"{c}/{by_category}/close", o).expect(200)
    assert s(balance(api, o, "productId=" + outside), "[0].quantity") == "2.0000"
    selected = api.create(o, c, {"warehouseId": warehouse, "scope": "selected", "items": [{"productId": outside}]})
    started = api.action(f"{c}/{selected}/start", o).expect(200)
    assert s(started, "items[0].expectedQuantity") == "2.0000"
    api.put(f"{c}/{selected}/items", {"items": []}, o).invalid("items")
    assert s(api.action(f"{c}/{selected}/cancel", o).expect(200), "status") == "cancelled"
    api.delete(f"{c}/{selected}", o).problem(409, "invalid_status")
