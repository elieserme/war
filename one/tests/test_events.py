"""The events of the sync (docs/12 §3.3): what a commit publishes, and GET /v1/sync/events, the
stream of the events service (core/events.py), from e2e/events_test.go"""

import asyncio
import json
import queue
import threading
import time
from datetime import UTC, datetime, timedelta

import pytest

from core import events
from tests.test_sales import method_id, open_cash, sale_body, stocked


@pytest.fixture(autouse=True)
def broker(monkeypatch):
    memory = events.MemoryBroker()
    monkeypatch.setattr(events, "_broker", memory)
    monkeypatch.setattr(events, "GATHER", 0.05)
    monkeypatch.setattr(events, "PING", 0.3)
    return memory


def published_since(broker, start: int, tenant: str) -> list[list[str]]:
    return [entities for t, entities in broker.published[start:] if t == tenant]


def test_a_commit_publishes_the_entities_it_changed_once(api, broker):
    o = api.signup("Loja A")
    start = len(broker.published)
    api.create(o, "/v1/brands", {"name": "Marca X"})
    assert published_since(broker, start, o.company_id) == [["brand"]]
    a = stocked(api, o, "A", "10")
    open_cash(api, o, "0")
    # A sale and its stock in one transaction: one message
    start = len(broker.published)
    body = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {
        "complete": True,
        "payments": [{"paymentMethodId": method_id(api, o, "cash"), "amount": "10.00"}],
    }
    api.post("/v1/sales-orders", body, o).expect(201)
    sale = published_since(broker, start, o.company_id)
    assert len(sale) == 1 and {"sales_order", "stock_balance"} <= set(sale[0]), sale
    # A write that changes nothing synced, or that fails, publishes nothing
    start = len(broker.published)
    api.create(o, "/v1/colors", {"name": "Azul"})
    body["items"] = [{"productId": a, "quantity": "100"}]
    body["payments"] = [{"paymentMethodId": method_id(api, o, "cash"), "amount": "1000.00"}]
    api.post("/v1/sales-orders", body, o).problem(409, "insufficient_stock")
    assert published_since(broker, start, o.company_id) == []


def test_the_expired_quotes_are_told(api, broker):
    from sales.models import SalesOrder
    from sales.tasks import expire_quotes

    o = api.signup("Loja A")
    a = stocked(api, o, "A", "10")
    quote = api.create(
        o, "/v1/sales-orders", sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {"status": "quote"}
    )
    SalesOrder.objects.filter(id=quote).update(valid_until=datetime.now(UTC).date() - timedelta(days=2))
    start = len(broker.published)
    # As the job commits
    with api.capture(execute=True):
        assert expire_quotes() == 1
    assert published_since(broker, start, o.company_id) == [["sales_order"]]


class Stream:
    """A GET /v1/sync/events on the ASGI app, run on a loop of its own thread"""

    def __init__(self, token: str | None, method: str = "GET", query: str = ""):
        self.messages = queue.Queue()
        self.loop = asyncio.new_event_loop()
        self.left = None
        headers = [(b"authorization", b"Bearer " + token.encode())] if token else []
        scope = {
            "type": "http",
            "method": method,
            "path": "/v1/sync/events",
            "query_string": query.encode(),
            "headers": headers,
        }
        self.thread = threading.Thread(target=lambda: self.loop.run_until_complete(self._drive(scope)), daemon=True)
        self.thread.start()
        self.start = self.messages.get(timeout=10)
        self.status = self.start["status"]
        self.headers = {k.decode(): v.decode() for k, v in self.start["headers"]}

    async def _drive(self, scope):
        self.left = asyncio.Event()
        asked = False

        async def receive():
            nonlocal asked
            if not asked:
                asked = True
                return {"type": "http.request", "body": b"", "more_body": False}
            await self.left.wait()
            return {"type": "http.disconnect"}

        async def send(message):
            self.messages.put(message)

        await events.application(scope, receive, send)
        self.messages.put(None)

    def body(self, wait: float = 5) -> str | None:
        """The next chunk of the body; None when it ended"""
        message = self.messages.get(timeout=wait)
        return None if message is None else message["body"].decode()

    def problem(self) -> dict:
        return json.loads(self.body())

    def next(self) -> list[str]:
        """The entities of the next change, within 5 s (the pings skipped)"""
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            chunk = self.body(max(deadline - time.monotonic(), 0.01))
            assert chunk is not None, "the stream ended"
            if chunk.startswith("event: change\n"):
                return json.loads(chunk.split("data: ", 1)[1])["entities"]
        raise AssertionError("no change")

    def until(self, entity: str) -> list[str]:
        while True:
            if entity in (entities := self.next()):
                return entities

    def quiet(self, wait: float) -> None:
        deadline = time.monotonic() + wait
        while (left := deadline - time.monotonic()) > 0:
            try:
                chunk = self.body(left)
            except queue.Empty:
                return
            assert chunk is None or not chunk.startswith("event: change"), chunk

    def ended(self, wait: float = 5) -> bool:
        deadline = time.monotonic() + wait
        while time.monotonic() < deadline:
            if self.messages.get(timeout=max(deadline - time.monotonic(), 0.01)) is None:
                return True
        return False

    def close(self) -> None:
        self.loop.call_soon_threadsafe(self.left.set)
        self.thread.join(5)


def test_the_events_tell_what_changed(committed_api, broker):
    api = committed_api
    o = api.signup("Loja A")
    other = api.signup("Loja B")
    stream = Stream(o.access)
    try:
        assert stream.status == 200
        assert stream.headers["content-type"] == "text/event-stream"
        assert stream.body() == "retry: 5000\n: ok\n\n"
        api.create(o, "/v1/brands", {"name": "Marca X"})
        assert stream.next() == ["brand"]
        # Another company's changes are not told
        api.create(other, "/v1/brands", {"name": "Marca Y"})
        stream.quiet(0.3)
        a = stocked(api, o, "A", "10")
        stream.until("stock_balance")
        open_cash(api, o, "0")
        stream.until("cash_session")
        body = sale_body(api, o, [{"productId": a, "quantity": "1"}]) | {
            "complete": True,
            "payments": [{"paymentMethodId": method_id(api, o, "cash"), "amount": "10.00"}],
        }
        api.post("/v1/sales-orders", body, o).expect(201)
        # A sale and its stock in one transaction: one change
        assert "stock_balance" in stream.until("sales_order")
        # A write that changes nothing synced tells nothing
        api.create(o, "/v1/colors", {"name": "Azul"})
        stream.quiet(0.3)
        # The pings keep the connection
        deadline = time.monotonic() + 5
        while stream.body() != ": ping\n\n":
            assert time.monotonic() < deadline, "no ping"
    finally:
        stream.close()
    # The client left: the subscription is gone
    assert broker.subscribers[o.company_id] == []


def test_the_stream_ends_when_the_token_expires(committed_api, monkeypatch):
    o = committed_api.signup("Loja A")
    start = events._start

    def expiring(request):
        caller, tenant, readable = start(request)
        caller.expires_at = datetime.now(UTC) + timedelta(milliseconds=300)
        return caller, tenant, readable

    monkeypatch.setattr(events, "_start", expiring)
    stream = Stream(o.access)
    assert stream.status == 200
    assert stream.ended()


def test_the_events_need_a_signed_in_user(committed_api):
    stream = Stream(None)
    assert stream.status == 401
    assert stream.headers["content-type"] == "application/problem+json"
    body = stream.problem()
    assert body["code"] == "unauthorized"
    assert body["requestId"] == stream.headers["x-request-id"]
    assert Stream("nada").problem()["code"] == "token_invalid"
    assert Stream("nada", "POST").status == 405
