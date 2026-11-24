"""The silent push to the phones (docs/13 §3.4): by the push service of Expo, at most one per device
in EVERY, the tokens Expo no longer knows cleared, off without the access token, from
e2e/push_test.go. Expo is a fake in place of the HTTP transport."""

import json
import threading
from datetime import timedelta

import pytest

from core import events, push, tasks
from tests.conftest import uuid_v7
from tests.test_devices import device

EXPO_URL = "https://expo.test/--/api/v2/push/send"


class FakeExpo:
    """Answers in place of Expo: every message ok, but the token "gone" is no longer registered"""

    def __init__(self):
        self.lock = threading.Lock()
        self.auth: list[str] = []
        self.urls: list[str] = []
        self.messages: list[dict] = []

    def __call__(self, url: str, headers: dict, body: bytes):
        batch = json.loads(body)
        with self.lock:
            self.urls.append(url)
            self.auth.append(headers.get("Authorization", ""))
            self.messages.extend(batch)
        tickets = []
        for m in batch:
            if m["to"] == "ExponentPushToken[gone]":
                tickets.append(
                    {"status": "error", "message": "not registered", "details": {"error": "DeviceNotRegistered"}}
                )
            else:
                tickets.append({"status": "ok", "id": "x"})
        return 200, json.dumps({"data": tickets}).encode()

    def to(self) -> list[str]:
        """The tokens pushed since the last call"""
        with self.lock:
            out = [m["to"] for m in self.messages]
            self.messages = []
        return out


@pytest.fixture
def expo(settings, monkeypatch) -> FakeExpo:
    fake = FakeExpo()
    monkeypatch.setattr(events, "_broker", events.MemoryBroker())
    monkeypatch.setattr(push, "transport", fake)
    settings.EXPO_PUSH_URL = EXPO_URL
    return fake


def with_push(body: dict, token: str) -> dict:
    return body | {"pushToken": token}


def test_the_phones_get_a_silent_push_when_the_company_changes(api, expo, settings, monkeypatch):
    o = api.signup("Loja A")
    seller = api.member(o, "seller")
    phone = uuid_v7()
    api.put("/v1/sync/devices/" + phone, with_push(device("android", 0), "ExponentPushToken[phone]"), seller).expect(
        201
    )
    gone = uuid_v7()
    api.put("/v1/sync/devices/" + gone, with_push(device("ios", 0), "ExponentPushToken[gone]"), o).expect(201)
    revoked = uuid_v7()
    api.put("/v1/sync/devices/" + revoked, with_push(device("ios", 0), "ExponentPushToken[revoked]"), o).expect(201)
    api.delete("/v1/sync/devices/" + revoked, o).expect(204)
    api.put("/v1/sync/devices/" + uuid_v7(), device("android", 0), o).expect(201)
    # Nothing was pushed while it was off
    assert expo.to() == []
    settings.EXPO_PUSH_ACCESS_TOKEN = "segredo"
    assert push.push(o.company_id) == 2
    assert sorted(expo.to()) == ["ExponentPushToken[gone]", "ExponentPushToken[phone]"]
    assert expo.auth[0] == "Bearer segredo"
    assert expo.urls[0] == EXPO_URL
    # The token Expo no longer knows is cleared
    assert api.get("/v1/sync/devices/" + gone, o).expect(200)["hasPushToken"] is False
    # Within the interval, nothing; after it, the device with a token
    assert push.push(o.company_id) == 0
    assert expo.to() == []
    monkeypatch.setattr(push, "EVERY", timedelta(0))
    assert push.push(o.company_id) == 1
    assert expo.to() == ["ExponentPushToken[phone]"]
    # Heard from a change of the company, on its own (the task runs at once in the tests)
    api.create(o, "/v1/brands", {"name": "Marca nova"})
    assert expo.to() == ["ExponentPushToken[phone]"]
    # The messages: data only, which wake the app without showing anything
    push.push(o.company_id)
    assert expo.messages == [
        {"to": "ExponentPushToken[phone]", "data": {"sync": True}, "_contentAvailable": True, "priority": "normal"}
    ]
    expo.to()
    # Without the access token, off
    settings.EXPO_PUSH_ACCESS_TOKEN = ""
    assert not push.enabled()
    api.create(o, "/v1/brands", {"name": "Outra marca"})
    assert expo.to() == []


def test_the_changes_of_a_second_queue_one_push(api, expo, settings, monkeypatch):
    o = api.signup("Loja A")
    settings.EXPO_PUSH_ACCESS_TOKEN = "segredo"
    queued = []
    monkeypatch.setattr(tasks.push_devices, "apply_async", lambda args, countdown: queued.append((args, countdown)))
    api.create(o, "/v1/brands", {"name": "Marca 1"})
    api.create(o, "/v1/brands", {"name": "Marca 2"})
    assert queued == [((o.company_id,), push.GATHER)]
