"""
The e2e tests of the API (docs/09), ported from the Go API's e2e package: the API in process
(Django's test client), each test in its own transaction with its own companies. The e-mails go
to Django's locmem outbox after the commit of the request that sent them.
"""

from __future__ import annotations

import json
import re
import uuid
from dataclasses import dataclass
from decimal import Decimal

import pytest
from django.core import mail
from django.test import Client

PASSWORD = "Senha@Forte2026"


@pytest.fixture(autouse=True)
def _settings(settings):
    settings.CELERY_TASK_ALWAYS_EAGER = True
    settings.EMAIL_BACKEND = "django.core.mail.backends.locmem.EmailBackend"
    settings.API_DOMAIN = []
    # Never the real BrasilAPI, ViaCEP or IBGE: test_utils turns them on against fakes
    settings.EXTERNAL_LOOKUPS_ENABLED = False
    # An in-process cache, empty for each test (the access cache stays on: its invalidation is
    # tested by every test that changes a role, a membership or a status and then calls the API)
    settings.CACHES = {"default": {"BACKEND": "django.core.cache.backends.locmem.LocMemCache"}}
    from django.core.cache import cache

    cache.clear()


def unique() -> str:
    return uuid.uuid4().hex[:8]


def email(name: str) -> str:
    return f"{name}+{unique()}@e2e.test"


def uuid_v7() -> str:
    return str(uuid.uuid7())


def cnpj_of(base12: str) -> str:
    """Adds the check digits: each character is worth its ASCII code - 48"""
    value = base12
    for _ in range(2):
        weight, total = len(value) - 7, 0
        for c in value:
            total += (ord(c) - 48) * weight
            weight = 9 if weight == 2 else weight - 1
        rest = total % 11
        value += "0" if rest < 2 else str(11 - rest)
    return value


def cnpj() -> str:
    """A valid alphanumeric CNPJ no other test uses"""
    return cnpj_of("1" + unique()[:6].upper() + "00001")


def numeric_cnpj() -> str:
    return cnpj_of(f"{uuid.uuid4().int % 100_000_000:08d}0001")


def signup_body(address: str, company: str, trade_name: str) -> dict:
    return {
        "user": {
            "name": "Dona " + trade_name,
            "email": address,
            "password": PASSWORD,
            "phone": "11999998888",
            "acceptTerms": True,
        },
        "company": {
            "cnpj": company,
            "legalName": trade_name + " LTDA",
            "tradeName": trade_name,
            "taxRegime": "simples_nacional",
        },
    }


def at(node, path: str):
    """The value at the path (a.b[0].c), None when missing"""
    for part in path.split("."):
        match = re.fullmatch(r"([^\[]*)(?:\[(\d+)\])?", part)
        name, index = match[1], match[2]
        if name:
            if not isinstance(node, dict):
                return None
            node = node.get(name)
        if index is not None:
            if not isinstance(node, list) or int(index) >= len(node):
                return None
            node = node[int(index)]
    return node


def s(node, path: str) -> str:
    value = at(node, path)
    assert value is not None, f"no {path} in {json.dumps(node, default=str)}"
    return text(value)


def text(value) -> str:
    if value is None:
        return ""
    if isinstance(value, str):
        return value
    if isinstance(value, Decimal):
        return str(value)
    return json.dumps(value)


def all_of(array, path: str) -> list[str]:
    assert isinstance(array, list), array
    return [text(at(e, path)) for e in array]


def find(array, field: str, value: str):
    for e in array:
        if text(at(e, field)) == value:
            return e
    raise AssertionError(f"no {field}={value} in {array}")


def json_of(value) -> str:
    return json.dumps(value, separators=(",", ":"), ensure_ascii=False, default=str)


@dataclass
class Session:
    access: str
    refresh: str
    user_id: str
    company_id: str
    email: str
    totp_step: int = 0


def session_of(auth, address: str) -> Session:
    return Session(s(auth, "accessToken"), s(auth, "refreshToken"), s(auth, "user.id"), s(auth, "company.id"), address)


class Reply:
    def __init__(self, response):
        self.status = response.status_code
        self.headers = response.headers
        self.body = response.content

    def text(self) -> str:
        return self.body.decode()

    def json(self):
        if not self.body:
            return None
        return json.loads(self.body, parse_float=Decimal)

    @property
    def content_type(self) -> str:
        return self.headers.get("Content-Type", "").split(";")[0].strip()

    def expect(self, status: int):
        assert self.status == status, f"expected {status}, got {self.status}: {self.text()}"
        return self.json()

    def problem(self, status: int, code: str):
        body = self.expect(status)
        assert self.content_type == "application/problem+json", self.text()
        assert body["status"] == status, self.text()
        assert body["code"] == code, f"code {body['code']!r}, want {code!r}: {self.text()}"
        assert isinstance(body.get("title"), str), self.text()
        assert body["requestId"] == self.headers.get("X-Request-Id"), self.text()
        return body

    def invalid(self, field: str):
        body = self.problem(422, "validation_error")
        assert isinstance((body.get("errors") or {}).get(field), list), f"no error on {field}: {self.text()}"

    def location_id(self) -> str:
        location = self.headers.get("Location")
        assert location, f"no Location: {self.status} {self.text()}"
        return location.rsplit("/", 1)[1]


class Api:
    def __init__(self, capture):
        self.client = Client()
        self.capture = capture

    def send(
        self,
        method: str,
        path: str,
        body=None,
        token: str = "",
        headers: dict | None = None,
        raw: str | None = None,
        content_type: str | None = None,
        data: bytes | None = None,
    ) -> Reply:
        extra = {"HTTP_ACCEPT": "application/json"}
        if token:
            extra["HTTP_AUTHORIZATION"] = "Bearer " + token
        host = None
        for name, value in (headers or {}).items():
            if name.lower() == "host":
                host = value
                continue
            extra["HTTP_" + name.upper().replace("-", "_")] = value
        if host:
            extra["HTTP_HOST"] = host
        payload, kind = None, None
        if raw is not None:
            payload, kind = raw, "application/json"
        elif data is not None:
            payload, kind = data, content_type
        elif body is not None:
            payload, kind = json_of(body), "application/json"
        args = {"content_type": kind} if kind else {}
        if payload is not None:
            args["data"] = payload
        with self.capture(execute=True):
            response = self.client.generic(method, path, **args, **extra)
        return Reply(response)

    def get(self, path, session=None) -> Reply:
        return self.send("GET", path, token=session.access if session else "")

    def post(self, path, body=None, session=None) -> Reply:
        return self.send("POST", path, {} if body is None else body, token=session.access if session else "")

    def put(self, path, body=None, session=None) -> Reply:
        return self.send("PUT", path, body, token=session.access if session else "")

    def delete(self, path, session=None) -> Reply:
        return self.send("DELETE", path, token=session.access if session else "")

    def create(self, session, path, body) -> str:
        reply = self.post(path, body, session)
        reply.expect(201)
        return reply.location_id()

    def signup(self, trade_name: str) -> Session:
        address = email("dona")
        auth = self.post("/v1/auth/signup", signup_body(address, cnpj(), trade_name)).expect(201)
        return session_of(auth, address)

    def signin(self, address: str, password: str) -> Session:
        auth = self.post("/v1/auth/signin", {"email": address, "password": password}).expect(200)
        return session_of(auth, address)

    def mailed_token(self, address: str, template: str) -> str:
        """The token in the link of the newest e-mail of this template sent to the address"""
        for message in reversed(mail.outbox):
            if address.lower() in [t.lower() for t in message.to]:
                if message.extra_headers.get("X-Decisao-Template") != template:
                    continue
                match = re.search(r"token=(\S+)", message.body)
                return match[1] if match else message.body
        raise AssertionError(f"no e-mail to {address}")

    def upload(self, method: str, path: str, session, name: str = "x.png", *fields: str) -> Reply:
        body, kind = file_form(png_image(), name, "image/png", *fields)
        return self.send(method, path, data=body, content_type=kind, token=session.access)

    def unit_id(self, session, code: str) -> str:
        return s(self.get(f"/v1/units?code={code}", session).expect(200), "[0].id")

    def action(self, path: str, session) -> Reply:
        """POST of an action without a body (null)"""
        return self.send("POST", path, raw="null", token=session.access)

    def role_id(self, session, code: str) -> str:
        roles = self.get("/v1/roles?size=100", session).expect(200)
        return s(find(roles, "code", code), "id")

    def invite(self, owner, address: str, role: str) -> str:
        """Invites the e-mail with the role; the token of the link in the e-mail"""
        self.post("/v1/users/invitations", {"email": address, "roleIds": [self.role_id(owner, role)]}, owner).expect(
            201
        )
        return self.mailed_token(address, "invite")

    def member(self, owner, role: str) -> Session:
        """A new member of the owner's company with the role, signed in"""
        address = email(role)
        token = self.invite(owner, address, role)
        auth = self.post(
            f"/v1/auth/invitations/{token}/accept", {"name": "Membro " + role, "password": PASSWORD}
        ).expect(200)
        return session_of(auth, address)

    def member_id(self, owner, address: str) -> str:
        members = self.get("/v1/users?size=100", owner).expect(200)
        return s(find(members, "user.email", address), "id")

    def store(self, session) -> str:
        return s(self.get("/v1/stores?sort=createdAt", session).expect(200), "[0].id")


def plans() -> None:
    """The plans of the migration (a test on committed transactions flushes them), the signup's
    without limits: the tests of the limits give a company a plan of their own"""
    import importlib

    from django.apps import apps

    from billing.models import Plan

    if not Plan.objects.exists():
        importlib.import_module("billing.migrations.0002_plans").plans(apps, None)
    Plan.objects.filter(is_default=True).update(max_users=None, max_stores=None)


@pytest.fixture
def api(db, django_capture_on_commit_callbacks) -> Api:
    plans()
    return Api(django_capture_on_commit_callbacks)


def png_image() -> bytes:
    import io

    from PIL import Image

    out = io.BytesIO()
    Image.new("RGB", (40, 30), (200, 30, 30)).save(out, "PNG")
    return out.getvalue()


def file_form(data: bytes, name: str, content_type: str, *fields: str) -> tuple[bytes, str]:
    """A multipart/form-data body with the file and the (name, value) pairs of fields"""
    boundary = "decisao-e2e-boundary"
    body = b""
    for key, value in zip(fields[::2], fields[1::2], strict=True):
        body += f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'.encode()
    body += (
        (
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{name}"\r\n'
            f"Content-Type: {content_type}\r\n\r\n"
        ).encode()
        + data
        + f"\r\n--{boundary}--\r\n".encode()
    )
    return body, f"multipart/form-data; boundary={boundary}"


@pytest.fixture
def committed_api(transactional_db) -> Api:
    """The API on committed transactions, for requests from several threads at once"""
    import contextlib

    plans()
    return Api(lambda execute=True: contextlib.nullcontext())


def mails(address: str, template: str) -> int:
    """The e-mails of the template sent to the address"""
    return sum(
        1
        for m in mail.outbox
        if address.lower() in [t.lower() for t in m.to] and m.extra_headers.get("X-Decisao-Template") == template
    )


def operator_account(address: str) -> str:
    """A platform operator written straight in the database, as the command does"""
    from django.db import transaction

    from operators.auth import create_account

    with transaction.atomic():
        return str(create_account(None, address, "Operadora", PASSWORD).id)


def operator(api: Api) -> tuple[Session, str]:
    """A signed-in operator (its second factor set up) and its TOTP secret"""
    from core.audit import now
    from operators.auth import step_of, totp_code

    address = email("operadora")
    operator_account(address)
    first = api.post("/v1/platform/auth/signin", {"email": address, "password": PASSWORD}).expect(200)
    assert first["step"] == "setup"
    secret = first["secret"]
    step = step_of(now())
    auth = api.post(
        "/v1/platform/auth/verify", {"challenge": first["challenge"], "code": totp_code(secret, step)}
    ).expect(200)
    return Session(auth["accessToken"], auth["refreshToken"], auth["account"]["id"], "", address, step), secret
