"""
The events of the sync (docs/12 §3.3), as the Go API's core/changes.go and syncer/events.go.

What changed: a save or delete of a synced model (core.sync.entities) marks its entity, and when
the transaction commits the entities of each company are published on Redis (sync:{tenant}),
once per transaction. A write that skips the signals (a queryset update, bulk_create) calls touch.
The same commit queues the silent push to the company's phones (core/push.py), with the push on.

The stream: GET /v1/sync/events, served by the events service (uvicorn on config.asgi_events,
the same image, only this route and /health), never by gunicorn. A text/event-stream that
subscribes to the company's channel and sends, gathered for a second and only the entities the
caller reads,

    event: change
    data: {"entities":["sales_order","stock_balance"]}

with a comment (": ping") every 25 s. It ends when the access token expires (the client renews
it and connects again), when the client leaves and when Redis is lost. With ?deviceId= (the
mobile, docs/13 §3.1) a revoked device answers 401 device_revoked and another user's 409
device_conflict, as GET /v1/sync/changes.
"""

from __future__ import annotations

import asyncio
import json
import logging
import time
import uuid
from collections import defaultdict
from urllib.parse import parse_qs

from django.conf import settings
from django.db import transaction
from django.db.models.signals import post_delete, post_save

from core import push

log = logging.getLogger("decisao")

CHANNEL = "sync:"
# How long the changes are gathered before they are sent, and between the pings; the tests
# shorten them
GATHER = 1.0
PING = 25.0


# ---- the brokers


class RedisBroker:
    def __init__(self, url: str):
        self.url = url
        self._client = None

    def publish(self, tenant: str, entities: list[str]) -> None:
        if self._client is None:
            import redis

            self._client = redis.Redis.from_url(self.url, socket_timeout=5)
        self._client.publish(CHANNEL + tenant, ",".join(entities))

    async def subscribe(self, tenant: str):
        import redis.asyncio as aioredis

        client = aioredis.Redis.from_url(self.url)
        pubsub = client.pubsub()
        await pubsub.subscribe(CHANNEL + tenant)
        return _RedisSubscription(client, pubsub)


class _RedisSubscription:
    def __init__(self, client, pubsub):
        self.client, self.pubsub = client, pubsub

    async def get(self, timeout: float) -> list[str]:
        """The entities of the next message within the timeout, [] when none came"""
        message = await self.pubsub.get_message(ignore_subscribe_messages=True, timeout=timeout)
        if not message:
            return []
        data = message["data"]
        return (data.decode() if isinstance(data, bytes) else str(data)).split(",")

    async def close(self) -> None:
        await self.pubsub.aclose()
        await self.client.aclose()


class MemoryBroker:
    """One process: the tests"""

    def __init__(self):
        self.subscribers: dict[str, list] = defaultdict(list)
        self.published: list[tuple[str, list[str]]] = []

    def publish(self, tenant: str, entities: list[str]) -> None:
        self.published.append((tenant, entities))
        for loop, queue in list(self.subscribers[tenant]):
            loop.call_soon_threadsafe(queue.put_nowait, entities)

    async def subscribe(self, tenant: str):
        entry = (asyncio.get_running_loop(), asyncio.Queue())
        self.subscribers[tenant].append(entry)
        return _MemorySubscription(self, tenant, entry)


class _MemorySubscription:
    def __init__(self, broker: MemoryBroker, tenant: str, entry):
        self.broker, self.tenant, self.entry = broker, tenant, entry

    async def get(self, timeout: float) -> list[str]:
        try:
            return await asyncio.wait_for(self.entry[1].get(), timeout)
        except TimeoutError:
            return []

    async def close(self) -> None:
        self.broker.subscribers[self.tenant].remove(self.entry)


_broker = None


def broker():
    global _broker
    if _broker is None:
        _broker = RedisBroker(settings.SYNC_REDIS_URL)
    return _broker


# ---- what changed


class _Batch:
    """The entities a transaction changed, by company, published when it commits"""

    def __init__(self):
        self.entities: dict[str, set[str]] = defaultdict(set)
        self.done = False

    def __call__(self):
        self.done = True
        for tenant, entities in self.entities.items():
            try:
                broker().publish(tenant, sorted(entities))
            except Exception as error:  # noqa: BLE001
                # The clients catch up on their next pull
                log.warning("Sync events: not published: %s", error)
            try:
                # The silent push to the phones (docs/13 §3.4), with the push on
                push.changed(tenant)
            except Exception as error:  # noqa: BLE001
                log.warning("Push: not queued: %s", error)


def touch(tenant: str, *entities: str) -> None:
    """The entities of the company changed: told to the streams when the transaction commits"""
    if not tenant or not entities:
        return
    connection = transaction.get_connection()
    if not connection.in_atomic_block:
        batch = _Batch()
        batch.entities[str(tenant)].update(entities)
        batch()
        return
    for _, callback, _ in connection.run_on_commit:
        if isinstance(callback, _Batch) and not callback.done:
            callback.entities[str(tenant)].update(entities)
            return
    batch = _Batch()
    batch.entities[str(tenant)].update(entities)
    transaction.on_commit(batch)


_names: dict = {}


def _changed(sender, instance, **_):
    touch(instance.tenant_id, _names[sender])


def connect() -> None:
    """The signals of the synced models (at startup)"""
    from core.sync import entities

    for e in entities():
        _names[e.model] = e.name
        post_save.connect(_changed, sender=e.model, weak=False, dispatch_uid="sync-save-" + e.name)
        post_delete.connect(_changed, sender=e.model, weak=False, dispatch_uid="sync-delete-" + e.name)


# ---- the stream


class _Request:
    """What core.access reads of a request"""

    def __init__(self, scope):
        self.method = scope["method"]
        self.path = scope["path"]
        self.query = parse_qs(scope.get("query_string", b"").decode("latin-1"), keep_blank_values=True)
        self.headers = {k.decode("latin-1").title(): v.decode("latin-1") for k, v in scope["headers"]}
        given = self.headers.get("X-Request-Id", "")
        from core.middleware import SAFE_ID

        self.request_id = given if SAFE_ID.fullmatch(given) else str(uuid.uuid4())


def _start(request: _Request):
    """The caller (401, 403) and the entities they read"""
    from django.db import close_old_connections

    from core import access
    from core.sync import check_device, entities

    close_old_connections()
    try:
        caller = access.authenticate(request)
        tenant = caller.company()
        caller.require("products.read")
        # The device that names itself (deviceId): revoked 401, another user's 409
        check_device(caller, tenant, (request.query.get("deviceId") or [None])[0])
        return caller, tenant, [e.name for e in entities() if caller.can(e.permission)]
    finally:
        close_old_connections()


async def _answer(send, request: _Request, response) -> None:
    headers = [(k.lower().encode(), v.encode()) for k, v in response.items()]
    headers.append((b"x-request-id", request.request_id.encode()))
    await send({"type": "http.response.start", "status": response.status_code, "headers": headers})
    await send({"type": "http.response.body", "body": response.content})


async def _events(scope, receive, send) -> None:
    from asgiref.sync import sync_to_async

    from core import problems

    request = _Request(scope)
    try:
        if request.method != "GET":
            raise problems.Problem(405, "method_not_allowed", "Método não permitido", "Use GET.")
        caller, tenant, readable = await sync_to_async(_start)(request)
    except problems.Problem as problem:
        await _answer(send, request, problem.response(request.request_id))
        return
    left = asyncio.Event()

    async def watch():
        while (await receive())["type"] != "http.disconnect":
            pass
        left.set()

    watcher = asyncio.create_task(watch())
    subscription = await broker().subscribe(tenant)
    try:
        await send(
            {
                "type": "http.response.start",
                "status": 200,
                "headers": [
                    (b"content-type", b"text/event-stream"),
                    (b"cache-control", b"no-cache"),
                    (b"x-accel-buffering", b"no"),
                    (b"x-request-id", request.request_id.encode()),
                ],
            }
        )

        async def write(text: str) -> None:
            await send({"type": "http.response.body", "body": text.encode(), "more_body": True})

        # The client waits 5 s to connect again after a drop; the comment opens the stream
        await write("retry: 5000\n: ok\n\n")
        end = caller.expires_at.timestamp() if caller.expires_at else None
        ping_at = time.monotonic() + PING
        gather_at = None
        pending: set[str] = set()
        while not left.is_set():
            now = time.monotonic()
            if end is not None and time.time() >= end:
                break
            if gather_at is not None and now >= gather_at:
                await write(
                    "event: change\ndata: " + json.dumps({"entities": sorted(pending)}, separators=(",", ":")) + "\n\n"
                )
                pending.clear()
                gather_at = None
            if now >= ping_at:
                await write(": ping\n\n")
                ping_at = now + PING
            deadline = min(d for d in (ping_at, gather_at, now + 1) if d is not None)
            for entity in await subscription.get(max(deadline - time.monotonic(), 0.01)):
                pending.update(name for name in readable if entity in (name, "*"))
            if pending and gather_at is None:
                gather_at = time.monotonic() + GATHER
        await send({"type": "http.response.body", "body": b"", "more_body": False})
    finally:
        watcher.cancel()
        await subscription.close()


async def _health(send) -> None:
    body = json.dumps({"status": "UP", "checks": []}).encode()
    await send({"type": "http.response.start", "status": 200, "headers": [(b"content-type", b"application/json")]})
    await send({"type": "http.response.body", "body": body})


async def application(scope, receive, send) -> None:
    """The ASGI app of the events service"""
    if scope["type"] == "lifespan":
        while True:
            message = await receive()
            if message["type"] == "lifespan.startup":
                await send({"type": "lifespan.startup.complete"})
            elif message["type"] == "lifespan.shutdown":
                await send({"type": "lifespan.shutdown.complete"})
                return
    if scope["type"] != "http":
        return
    if scope["path"] == "/v1/sync/events":
        await _events(scope, receive, send)
    elif scope["path"] in ("/health", "/health/live", "/health/ready"):
        await _health(send)
    else:
        from core import problems

        request = _Request(scope)
        await _answer(send, request, problems.not_found("Rota não encontrada.").response(request.request_id))
