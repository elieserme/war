"""The mobile offline (docs/13 §3): the devices, the profile mobile of the sync, the sale made offline
that arrives after its cash session closed, and the permissions of the offline, from
e2e/devices_test.go"""

from datetime import UTC, datetime, timedelta
from urllib.parse import quote

import pytest

from core import events, sync
from tests.conftest import all_of, at, uuid_v7
from tests.test_events import Stream
from tests.test_sales import account_balance, cash_account, method_id, open_cash, sale_body, stocked
from tests.test_sync import changes, of_entity


@pytest.fixture(autouse=True)
def _settle(monkeypatch):
    # What a test writes is answered at once
    monkeypatch.setattr(sync, "SETTLE", timedelta(0))


def device(platform: str, pending: int) -> dict:
    return {"platform": platform, "name": "Celular", "appVersion": "1.0.0", "pending": pending}


def test_a_device_registers_once_and_can_be_revoked(api):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    other = api.signup("Loja B")
    phone = uuid_v7()
    # The first time, 201 and the number of the company; then the same number
    first = api.put("/v1/sync/devices/" + phone, device("android", 0), seller).expect(201)
    assert first["number"] == 1
    assert first["userId"] == seller.user_id
    assert first["hasPushToken"] is False
    assert "pushToken" not in first
    again = api.put("/v1/sync/devices/" + phone, device("android", 3) | {"pushToken": "ExponentPushToken[abc]"}, seller)
    again = again.expect(200)
    assert again["number"] == 1
    assert again["pending"] == 3
    assert again["hasPushToken"] is True
    # The token is kept when not sent, and "" clears it
    assert api.put("/v1/sync/devices/" + phone, device("android", 3), seller).expect(200)["hasPushToken"] is True
    clear = device("android", 3) | {"pushToken": ""}
    assert api.put("/v1/sync/devices/" + phone, clear, seller).expect(200)["hasPushToken"] is False
    tablet = uuid_v7()
    assert api.put("/v1/sync/devices/" + tablet, device("ios", 0), o).expect(201)["number"] == 2
    # The id is the key alone (docs/12 §3.4): the same id in another company is a conflict (in the
    # Go API, keyed by the company too, it is another device there, 201); by another user as well
    api.put("/v1/sync/devices/" + phone, device("ios", 0), other).problem(409, "device_conflict")
    api.put("/v1/sync/devices/" + phone, device("android", 0), o).problem(409, "device_conflict")
    api.put("/v1/sync/devices/" + phone, device("blackberry", 0), seller).invalid("platform")
    api.put("/v1/sync/devices/" + phone, {"platform": "android", "pending": -1}, seller).invalid("pending")
    api.put("/v1/sync/devices/" + phone, device("android", 0)).problem(401, "unauthorized")
    # Their own; another's with users.read
    assert all_of(api.get("/v1/sync/devices", seller).expect(200), "id") == [phone]
    api.get("/v1/sync/devices?userId=" + o.user_id, seller).problem(403, "forbidden")
    assert all_of(api.get("/v1/sync/devices?userId=" + seller.user_id, o).expect(200), "id") == [phone]
    assert api.get("/v1/sync/devices/" + phone, o).expect(200)["number"] == 1
    api.get("/v1/sync/devices/" + tablet, seller).problem(404, "not_found")
    # The sync names its device: another user's is refused
    api.get("/v1/sync/changes?limit=1&deviceId=" + phone, seller).expect(200)
    api.get("/v1/sync/changes?limit=1&deviceId=" + phone, o).problem(409, "device_conflict")
    api.get("/v1/sync/changes?limit=1&deviceId=nada", seller).invalid("deviceId")
    # Revoked by who edits the users: the device is refused from then on, and stays listed
    api.delete("/v1/sync/devices/" + tablet, seller).problem(404, "not_found")
    api.delete("/v1/sync/devices/" + phone, o).expect(204)
    api.delete("/v1/sync/devices/" + phone, seller).expect(204)
    api.put("/v1/sync/devices/" + phone, device("android", 0), seller).problem(401, "device_revoked")
    api.get("/v1/sync/changes?limit=1&deviceId=" + phone, seller).problem(401, "device_revoked")
    assert at(api.get("/v1/sync/devices", seller).expect(200), "[0].revokedAt") is not None
    # Without a device, the sync is as before (the desktop)
    api.get("/v1/sync/changes?limit=1", seller).expect(200)
    # Their own, revoked by themselves
    api.delete("/v1/sync/devices/" + tablet, o).expect(204)
    api.delete("/v1/sync/devices/" + uuid_v7(), o).problem(404, "not_found")


def test_the_stream_refuses_a_revoked_device(committed_api, monkeypatch):
    """GET /v1/sync/events is served by the events service (core/events.py), not by the API: the
    part of the Go test that asks it, on the ASGI app"""
    monkeypatch.setattr(events, "_broker", events.MemoryBroker())
    api = committed_api
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    phone = uuid_v7()
    api.put("/v1/sync/devices/" + phone, device("android", 0), seller).expect(201)
    conflict = Stream(o.access, query="deviceId=" + phone)
    assert conflict.status == 409
    assert conflict.problem()["code"] == "device_conflict"
    invalid = Stream(seller.access, query="deviceId=nada")
    assert invalid.status == 422
    api.delete("/v1/sync/devices/" + phone, seller).expect(204)
    revoked = Stream(seller.access, query="deviceId=" + phone)
    assert revoked.status == 401
    assert revoked.problem()["code"] == "device_revoked"
    stream = Stream(seller.access)
    try:
        assert stream.status == 200
    finally:
        stream.close()


def mobile_changes(api, session) -> list:
    out, since = [], ""
    for _ in range(100):
        page = api.get("/v1/sync/changes?profile=mobile&limit=1000&since=" + quote(since), session).expect(200)
        out.extend(page["changes"])
        since = page["cursor"]
        if not page["more"]:
            return out
    raise AssertionError("more after 100 pages")


def test_the_mobile_profile_keeps_less(api):
    from sales.models import SalesOrder

    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    a = stocked(api, o, "A", "10")
    mine = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    old = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]))
    SalesOrder.objects.filter(id=old).update(issue_date=datetime.now(UTC).date() - timedelta(days=40))
    theirs = api.create(seller, "/v1/sales-orders", sale_body(api, seller, [{"productId": a, "quantity": "1"}]))
    customer = api.create(o, "/v1/partners", {"personType": "individual", "name": "Cliente", "isCustomer": True})

    def order(session) -> str:
        return api.create(
            session,
            "/v1/service-orders",
            {
                "storeId": api.store(session),
                "customerId": customer,
                "reportedIssue": "Não liga",
                "equipments": [{"equipmentType": "Celular"}],
            },
        )

    own_order, their_order = order(o), order(seller)
    closed = open_cash(api, o, "0")
    api.post(f"/v1/cash-sessions/{closed}/close", {"closingAmountDeclared": "0"}, o).expect(200)
    opened = open_cash(api, o, "0")
    # The desktop: every sale of the 90 days (sales.view_all), every order, the sessions
    desktop, desktop_cursor = changes(api, o)
    for id_ in (mine, old, theirs):
        assert of_entity(desktop, "sales_order")[id_] == "upsert", id_
    assert len(of_entity(desktop, "service_order")) == 2
    assert len(of_entity(desktop, "cash_session")) == 2
    # The mobile: their own sales of the 30 days, their orders, the open session
    listed = mobile_changes(api, o)
    assert of_entity(listed, "sales_order") == {mine: "upsert"}
    orders = of_entity(listed, "service_order")
    assert orders == {own_order: "upsert"}
    assert their_order not in orders
    assert of_entity(listed, "cash_session") == {opened: "upsert"}
    # Another profile is another scope
    mobile = api.get("/v1/sync/changes?limit=1&profile=mobile", o).expect(200)
    assert mobile["scope"] != api.get("/v1/sync/changes?limit=1", o).expect(200)["scope"]
    api.get("/v1/sync/changes?profile=mobile&since=" + quote(desktop_cursor), o).problem(410, "sync_reset")
    api.get("/v1/sync/changes?profile=celular", o).invalid("profile")
    assert (
        api.get("/v1/sync/changes?limit=1&profile=desktop", o).expect(200)["scope"]
        == api.get("/v1/sync/changes?limit=1", o).expect(200)["scope"]
    )


def test_an_offline_sale_joins_the_session_open_when_it_was_made(api):
    from finance.models import CashSession

    o = api.signup("Loja A")
    a = stocked(api, o, "A", "50")
    account = cash_account(api, o)
    cash = method_id(api, o, "cash")
    session = open_cash(api, o, "0")
    # The session was opened two hours ago; a sale of 50.00 was made on a phone an hour ago
    CashSession.objects.filter(id=session).update(opened_at=datetime.now(UTC) - timedelta(hours=2))
    made_at = datetime.now(UTC) - timedelta(hours=1)

    def offline(at_: datetime, amount: str) -> dict:
        return sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {
            "id": uuid_v7(),
            "channel": "mobile",
            "complete": True,
            "offlineAt": at_.isoformat(),
            "payments": [{"paymentMethodId": cash, "amount": amount}],
        }

    # The phone still has it in its queue: the closing warns
    phone = uuid_v7()
    api.put("/v1/sync/devices/" + phone, device("android", 1), o).expect(201)
    summary = api.get(f"/v1/cash-sessions/{session}/summary", o).expect(200)
    assert at(summary, "pendingDevices[0].id") == phone
    assert at(summary, "pendingDevices[0].pending") == 1
    # Counted with the money of the sale: a surplus of 50.00
    closed = api.post(f"/v1/cash-sessions/{session}/close", {"closingAmountDeclared": "50.00"}, o).expect(200)
    assert closed["difference"] == "50.00"
    assert account_balance(api, o, account) == "50.00"
    # It arrives: it joins the closed session, which explains the surplus
    body = offline(made_at, "50.00")
    sale = api.post("/v1/sales-orders", body, o).expect(201)
    assert sale["cashSessionId"] == session
    assert sale["lateEntry"] is True
    assert sale["status"] == "completed"
    late = api.get("/v1/cash-sessions/" + session, o).expect(200)
    assert late["status"] == "closed"
    assert late["closingAmountExpected"] == "50.00"
    assert late["difference"] == "0.00"
    assert late["lateCash"] == "50.00"
    # The account keeps the amount counted
    assert account_balance(api, o, account) == "50.00"
    assert api.get(f"/v1/cash-sessions/{session}/summary", o).expect(200)["expected"] == "50.00"
    # Sent again: the same sale, nothing counted twice
    api.post("/v1/sales-orders", body, o).expect(200)
    assert api.get("/v1/cash-sessions/" + session, o).expect(200)["lateCash"] == "50.00"
    # A sale made before any session, with one open now: it joins the open one
    now = open_cash(api, o, "0")
    CashSession.objects.filter(id=now).update(opened_at=datetime.now(UTC) - timedelta(minutes=30))
    before = api.post("/v1/sales-orders", offline(datetime.now(UTC) - timedelta(hours=5), "50.00"), o).expect(201)
    assert before["cashSessionId"] == now
    assert before["lateEntry"] is False
    # Made in the open one: as before (the newest session that was open then)
    in_open = api.post("/v1/sales-orders", offline(datetime.now(UTC), "50.00"), o).expect(201)
    assert in_open["cashSessionId"] == now
    assert in_open["lateEntry"] is False
    # No session then nor now: a conflict in the queue
    api.post(f"/v1/cash-sessions/{now}/close", {"closingAmountDeclared": "100.00"}, o).expect(200)
    late_again = offline(datetime.now(UTC) - timedelta(hours=5), "50.00")
    api.post("/v1/sales-orders", late_again, o).problem(409, "cash_session_required")


def test_the_offline_needs_its_permission(api):
    o = api.signup("Loja A")
    a = stocked(api, o, "A", "10")
    # A role that sells and opens orders, online only
    codes = [
        "stores.read",
        "products.read",
        "partners.read",
        "partners.create",
        "payment_methods.read",
        "sales.read",
        "sales.create",
        "sales.complete",
        "cash_sessions.open",
        "service_orders.read",
        "service_orders.create",
    ]
    role = {"code": "balcao_online", "name": "Balcão online", "permissionCodes": codes}
    api.post("/v1/roles", role, o).expect(201)
    clerk = api.member(o, "balcao_online")
    open_cash(api, clerk, "0")
    body = sale_body(api, clerk, [{"productId": a, "quantity": "1"}]) | {
        "id": uuid_v7(),
        "complete": True,
        "payments": [{"paymentMethodId": method_id(api, o, "cash"), "amount": "10.00"}],
        "offlineAt": datetime.now(UTC).isoformat(),
    }
    api.post("/v1/sales-orders", body, clerk).problem(403, "forbidden")
    del body["offlineAt"]
    api.post("/v1/sales-orders", body, clerk).expect(201)
    customer = api.create(o, "/v1/partners", {"personType": "individual", "name": "Cliente", "isCustomer": True})
    order = {
        "storeId": api.store(clerk),
        "customerId": customer,
        "reportedIssue": "Não liga",
        "equipments": [{"equipmentType": "Celular"}],
        "offlineAt": datetime.now(UTC).isoformat(),
    }
    api.post("/v1/service-orders", order, clerk).problem(403, "forbidden")
    # The system roles that sell have it
    seller = api.member(o, "seller")
    order["offlineAt"] = datetime.now(UTC).isoformat()
    api.post("/v1/service-orders", order, seller).expect(201)


def test_the_roles_that_create_get_the_offline_by_the_migration(api):
    """The data migration (accounts 0008): a role that creates sales or service orders keeps
    doing it offline"""
    import importlib

    from django.apps import apps
    from django.contrib.auth.models import Permission

    from accounts.models import Role

    o = api.signup("Loja A")
    codes = ["products.read", "sales.read", "sales.create", "service_orders.read"]
    api.post("/v1/roles", {"code": "antigo", "name": "Antigo", "permissionCodes": codes}, o).expect(201)
    seller = Role.objects.get(tenant_id=o.company_id, code="seller")
    old = Role.objects.get(tenant_id=o.company_id, code="antigo")
    offline = Permission.objects.filter(codename__in=("sales.offline", "service_orders.offline"))
    seller.group.permissions.remove(*offline)
    importlib.import_module("accounts.migrations.0008_offline").grant(apps, None)

    def granted(role) -> set[str]:
        names = role.group.permissions.filter(codename__endswith=".offline").values_list("codename", flat=True)
        return set(names)

    assert granted(seller) == {"sales.offline", "service_orders.offline"}
    assert granted(old) == {"sales.offline"}
