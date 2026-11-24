"""The sync of an offline client (the desktop, docs/12 §3, §4): GET /v1/sync/changes and what it
sends back made offline (the client's ids, offlineAt, stockReview), from e2e/sync_test.go"""

from datetime import UTC, datetime, timedelta
from urllib.parse import quote

import pytest

from core import sync
from tests.conftest import all_of, at, s, uuid_v7
from tests.test_sales import available, method_id, open_cash, sale_body, stocked


@pytest.fixture(autouse=True)
def _settle(monkeypatch):
    # What a test writes is answered at once
    monkeypatch.setattr(sync, "SETTLE", timedelta(0))


def changes(api, session, since: str = "", limit: int = 1000):
    """Follows the cursor until more is false: the changes of every page, and the cursor"""
    out = []
    for _ in range(100):
        path = f"/v1/sync/changes?limit={limit}"
        if since:
            path += "&since=" + quote(since)
        page = api.get(path, session).expect(200)
        out.extend(page["changes"])
        since = page["cursor"]
        if not page["more"]:
            return out, since
    raise AssertionError("more after 100 pages")


def of_entity(changes_, entity: str) -> dict:
    return {c["id"]: c["op"] for c in changes_ if c["entity"] == entity}


def data_of(changes_, id_: str):
    return next(c for c in changes_ if c["id"] == id_).get("data")


def test_the_sync_loads_everything_then_what_changed(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "19.90")
    brand = api.create(o, "/v1/brands", {"name": "Marca X"})
    # The first load, in small pages: every page joined is the whole company
    first, cursor = changes(api, o, "", 3)
    every, _ = changes(api, o)
    assert len(first) == len(every)
    assert of_entity(every, "store")[api.store(o)] == "upsert"
    assert of_entity(every, "product")[a] == "upsert"
    assert of_entity(every, "brand")[brand] == "upsert"
    assert of_entity(every, "payment_method")
    assert len(of_entity(every, "warehouse")) == 1
    # Each row as its GET answers it
    assert s(data_of(every, a), "sku") == "A"
    assert s(data_of(every, a), "salePrice") == s(api.get("/v1/products/" + a, o).expect(200), "salePrice")
    balances = of_entity(every, "stock_balance")
    assert len(balances) == 1
    for id_ in balances:
        assert s(data_of(every, id_), "productId") == a
        assert s(data_of(every, id_), "available") == "10.0000"
    # Nothing changed: nothing comes
    none, cursor = changes(api, o, cursor, 100)
    assert none == []
    # A change, a delete and a sale: only those
    body = {"sku": "A", "name": "Produto A novo", "unitId": api.unit_id(o, "UN"), "salePrice": "21.00"}
    api.put("/v1/products/" + a, body, o).expect(204)
    api.delete("/v1/brands/" + brand, o).expect(204)
    sale = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    following, cursor = changes(api, o, cursor, 100)
    assert of_entity(following, "product")[a] == "upsert"
    assert s(data_of(following, a), "name") == "Produto A novo"
    assert of_entity(following, "brand")[brand] == "delete"
    assert of_entity(following, "sales_order")[sale] == "upsert"
    assert "data" not in following[-1], "a delete has no data"
    # Only the items of a sale changed: the sale comes again
    api.put("/v1/sales-orders/" + sale, sale_body(api, o, [{"productId": a, "quantity": "3"}]), o).expect(204)
    items, cursor = changes(api, o, cursor, 100)
    assert of_entity(items, "sales_order")[sale] == "upsert"
    assert s(data_of(items, sale), "items[0].quantity") == "3.0000"
    # A product deleted and restored is there: not a delete
    gone = api.create(
        o, "/v1/products", {"sku": "G", "name": "Volta", "unitId": api.unit_id(o, "UN"), "salePrice": "1"}
    )
    _, cursor = changes(api, o, cursor, 100)
    api.delete("/v1/products/" + gone, o).expect(204)
    api.action(f"/v1/products/{gone}/restore", o).expect(200)
    back, _ = changes(api, o, cursor, 100)
    assert of_entity(back, "product")[gone] == "upsert"


def test_the_sync_shows_only_what_the_user_sees(api):
    o = api.signup("Loja A")
    other = api.signup("Loja B")
    seller = api.member(o, "seller")
    a = stocked(api, o, "A", "10")
    hidden = stocked(api, other, "B", "10")
    mine = api.create(seller, "/v1/sales-orders", sale_body(api, seller, [{"productId": a, "quantity": "1"}]))
    owners = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    supplier = api.create(
        o, "/v1/partners", {"personType": "company", "name": "Fornecedor", "isSupplier": True, "isCustomer": False}
    )
    customer = api.create(o, "/v1/partners", {"personType": "individual", "name": "Cliente", "isCustomer": True})
    seen, seller_cursor = changes(api, seller)
    # Without sales.view_all, their own sales; the other company's nothing
    sales = of_entity(seen, "sales_order")
    assert sales[mine] == "upsert"
    assert owners not in sales
    assert hidden not in of_entity(seen, "product")
    # The customers only
    assert of_entity(seen, "partner")[customer] == "upsert"
    assert supplier not in of_entity(seen, "partner")
    # Without products.view_cost, no costs
    assert at(data_of(seen, a), "costPrice") is None
    # The owner sees more: a cursor of another scope starts over
    owner = api.get("/v1/sync/changes?limit=1", o).expect(200)
    assert owner["scope"] != api.get("/v1/sync/changes?limit=1", seller).expect(200)["scope"]
    api.get("/v1/sync/changes?since=" + quote(seller_cursor), o).problem(410, "sync_reset")
    api.get("/v1/sync/changes?since=nada", o).invalid("since")
    api.get("/v1/sync/changes?limit=1001", o).invalid("limit")
    api.get("/v1/sync/changes").problem(401, "unauthorized")


def test_an_offline_sale_is_kept_once_and_may_take_more_than_the_stock(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "10")
    open_cash(api, o, "0")
    id_ = uuid_v7()
    yesterday = datetime.now(UTC) - timedelta(hours=26)
    payments = [{"paymentMethodId": method_id(api, o, "cash"), "amount": "120.00"}]
    body = sale_body(api, o, [{"productId": a, "quantity": "12"}]) | {
        "id": id_,
        "channel": "desktop",
        "complete": True,
        "offlineAt": yesterday.isoformat(),
        "payments": payments,
    }
    # Online, 12 of 10 is refused; offline it goes in, to be checked
    online = sale_body(api, o, [{"productId": a, "quantity": "12"}]) | {"complete": True, "payments": payments}
    api.post("/v1/sales-orders", online, o).problem(409, "insufficient_stock")
    sale = api.post("/v1/sales-orders", body, o).expect(201)
    assert sale["id"] == id_
    assert sale["status"] == "completed"
    assert sale["channel"] == "desktop"
    assert sale["stockReview"] is True
    assert sale["issueDate"] == (yesterday - timedelta(hours=3)).date().isoformat()
    assert available(api, o, a) == "-2.0000"
    # Sent again (the answer was lost): the same sale, nothing taken twice
    again = api.post("/v1/sales-orders", body, o).expect(200)
    assert again["code"] == sale["code"]
    assert available(api, o, a) == "-2.0000"
    from sales.models import SalesOrder

    assert SalesOrder.objects.of(o.company_id).count() == 1
    # The filter of the ones to check
    assert all_of(api.get("/v1/sales-orders?stockReview=true", o).expect(200), "id") == [id_]
    # The bell counts it until someone checks the stock (the review); again, the same sale
    assert api.get("/v1/dashboard/summary", o).expect(200)["salesToReview"] == 1
    reviewed = api.post(f"/v1/sales-orders/{id_}/review", None, o).expect(200)
    assert reviewed["stockReview"] is False
    assert reviewed["status"] == "completed"
    assert api.get("/v1/dashboard/summary", o).expect(200)["salesToReview"] == 0
    assert all_of(api.get("/v1/sales-orders?stockReview=true", o).expect(200), "id") == []
    api.post(f"/v1/sales-orders/{id_}/review", None, o).expect(200)
    # Within the stock, nothing to check; a clock ahead is taken as now
    b = sale_body(api, o, [{"productId": stocked(api, o, "B", "5"), "quantity": "1"}]) | {
        "id": uuid_v7(),
        "complete": True,
        "offlineAt": (datetime.now(UTC) + timedelta(hours=48)).isoformat(),
        "payments": [{"paymentMethodId": method_id(api, o, "cash"), "amount": "5.00"}],
    }
    ahead = api.post("/v1/sales-orders", b, o).expect(201)
    assert ahead["stockReview"] is False
    assert datetime.fromisoformat(ahead["offlineAt"]) <= datetime.now(UTC)
    # Not offline: not taken, and never set by a PUT
    draft = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    put = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {"offlineAt": yesterday.isoformat()}
    api.put("/v1/sales-orders/" + draft, put, o).expect(204)
    assert api.get("/v1/sales-orders/" + draft, o).expect(200).get("offlineAt") is None


def test_an_offline_service_order_and_customer_are_kept_once(api):
    o = api.signup("Loja A")
    customer = uuid_v7()
    # The bodies as the desktop sends them (userviceorder.pas)
    partner = {
        "id": customer,
        "personType": "individual",
        "name": "Cliente do balcão",
        "document": None,
        "mobile": "(11) 98888-7777",
        "isCustomer": True,
    }
    assert api.post("/v1/partners", partner, o).expect(201)["id"] == customer
    assert api.post("/v1/partners", partner, o).expect(200)["name"] == "Cliente do balcão"
    order = uuid_v7()
    opened = (datetime.now(UTC) - timedelta(hours=3)).replace(microsecond=0)
    body = {
        "id": order,
        "storeId": api.store(o),
        "customerId": customer,
        "reportedIssue": "Não liga",
        "priority": "urgent",
        "contactPhone": "(11) 98888-7777",
        "promisedAt": (datetime.now(UTC) + timedelta(hours=72)).replace(microsecond=0).isoformat(),
        "equipments": [
            {
                "equipmentType": "Celular",
                "brand": "Motorola",
                "model": "G8",
                "serialNumber": None,
                "imei": "359876543210987",
                "accessories": "Capa",
                "condition": None,
            }
        ],
        "offlineAt": opened.isoformat(),
    }
    first = api.post("/v1/service-orders", body, o).expect(201)
    assert datetime.fromisoformat(first["openedAt"]) == opened
    assert first["priority"] == "urgent"
    assert len(first["equipments"]) == 1
    assert api.post("/v1/service-orders", body, o).expect(200)["code"] == first["code"]
    from services.models import ServiceOrder

    assert ServiceOrder.objects.of(o.company_id).count() == 1
