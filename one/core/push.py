"""
The silent push to the phones (docs/13 §3.4), as the Go API's syncer/push.go: when something of a
company changes, its devices with a push token get a push with no text, which wakes the background
sync of the app (13 §7) even with the app closed.

The changes are the ones the event streams hear (core/events.py): when a transaction commits, the
companies it changed are published on Redis and, with the push on, a task (push_devices) is queued
for each one, a second later (a sale moves the sale, the stock and the cash at once). The task of a
company is queued once per second at most (a cache key), and a device gets at most one push every
EVERY (the systems drop the excess anyway). Several workers can run the task of a company: the
update that stamps pushed_at is the one place that decides, so a device is pushed once.

By the push service of Expo (EXPO_PUSH_ACCESS_TOKEN; without it, off); a token Expo says is no
longer registered is cleared. transport is the HTTP call (the tests put a fake Expo in its place).
"""

from __future__ import annotations

import json
import logging
import urllib.error
import urllib.request
from datetime import timedelta

from django.conf import settings
from django.db import connection, transaction

log = logging.getLogger("decisao")

# The least time between two pushes to a device; the tests shorten it
EVERY = timedelta(minutes=5)
# How long the changes of a company are gathered before its push
GATHER = 1.0
# The messages per call to Expo (its limit is 100)
BATCH = 100


def enabled() -> bool:
    return bool(settings.EXPO_PUSH_ACCESS_TOKEN)


def transport(url: str, headers: dict, body: bytes) -> tuple[int, bytes]:
    request = urllib.request.Request(url, data=body, method="POST", headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=15) as response:  # noqa: S310 (the URL of the settings)
            return response.status, response.read(1 << 20)
    except urllib.error.HTTPError as error:
        return error.code, error.read(1 << 20)


def changed(tenant: str) -> None:
    """Something of the company changed (a commit): its push, in GATHER, once for the changes
    gathered meanwhile"""
    if not enabled():
        return
    from django.core.cache import cache

    from core.tasks import push_devices

    # The first change of the second queues the task; the next ones are covered by it
    if cache.add("sync-push:" + tenant, 1, timeout=max(int(GATHER), 1)):
        push_devices.apply_async((tenant,), countdown=GATHER)


def push(tenant: str) -> int:
    """Sends a push to the devices of the company not pushed in the last EVERY: how many"""
    from core.models import SyncDevice

    table = SyncDevice._meta.db_table
    with transaction.atomic(), connection.cursor() as cursor:
        cursor.execute(
            f"update {table} set pushed_at = now() where tenant_id = %s and push_token is not null"  # noqa: S608 (the table of the model)
            " and revoked_at is null and (pushed_at is null or pushed_at <= now() - make_interval(secs => %s))"
            " returning id, push_token",
            [tenant, EVERY.total_seconds()],
        )
        targets = [(str(id_), token) for id_, token in cursor.fetchall()]
    for start in range(0, len(targets), BATCH):
        batch = targets[start : start + BATCH]
        gone = send(batch)
        if gone:
            forget(tenant, gone)
    return len(targets)


def send(batch: list[tuple[str, str]]) -> list[tuple[str, str]]:
    """Posts the messages; the devices whose token Expo no longer knows"""
    # No title nor body: a data message, which wakes the app without showing anything
    messages = [
        {"to": token, "data": {"sync": True}, "_contentAvailable": True, "priority": "normal"} for _, token in batch
    ]
    headers = {
        "Content-Type": "application/json",
        "Accept": "application/json",
        "Authorization": "Bearer " + settings.EXPO_PUSH_ACCESS_TOKEN,
    }
    status, raw = transport(settings.EXPO_PUSH_URL, headers, json.dumps(messages).encode())
    if status != 200:
        raise RuntimeError(f"expo push: {status} {raw.decode(errors='replace').strip()[:300]}")
    tickets = (json.loads(raw or b"{}") or {}).get("data") or []
    gone = []
    for target, ticket in zip(batch, tickets, strict=False):
        if (
            isinstance(ticket, dict)
            and ticket.get("status") == "error"
            and (ticket.get("details") or {}).get("error") == "DeviceNotRegistered"
        ):
            gone.append(target)
    return gone


def forget(tenant: str, gone: list[tuple[str, str]]) -> None:
    """Clears the tokens Expo no longer knows (the app was removed, the token changed), only when
    the device still has that token"""
    from core.models import SyncDevice

    with transaction.atomic():
        for id_, token in gone:
            SyncDevice.objects.of(tenant).filter(id=id_, push_token=token).update(push_token=None)
