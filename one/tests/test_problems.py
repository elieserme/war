"""Every failure is application/problem+json with the request id (docs/02 §8.2), from e2e/problem_test.go"""

import uuid

from tests.conftest import json_of, s, uuid_v7


def is_uuid(text: str) -> bool:
    try:
        uuid.UUID(text)
    except ValueError, TypeError:
        return False
    return len(text) == 36


def test_too_large_bodies(api):
    owner = api.signup("Loja A")
    big = '{"name":"' + "a" * (12 * 1024 * 1024) + '"}'
    api.send("POST", "/v1/colors", raw=big, token=owner.access).problem(413, "payload_too_large")


def test_every_response_has_a_request_id(api):
    reply = api.get("/health")
    assert reply.status == 200
    assert is_uuid(reply.headers.get("X-Request-Id"))
    # The client's id is kept when it is a safe token, and replaced when it is not
    reply = api.send("GET", "/health", headers={"X-Request-Id": "pedido-42.a_b"})
    assert reply.headers.get("X-Request-Id") == "pedido-42.a_b"
    reply = api.send("GET", "/health", headers={"X-Request-Id": "bad id"})
    assert is_uuid(reply.headers.get("X-Request-Id"))


def test_the_problem_carries_the_request_id_of_the_header(api):
    reply = api.send("GET", "/v1/colors", headers={"X-Request-Id": "rastreio-1"})
    body = reply.problem(401, "unauthorized")
    assert reply.headers.get("X-Request-Id") == "rastreio-1"
    assert s(body, "type") == "https://decisao.net/errors/unauthorized"


def test_not_found(api):
    owner = api.signup("Loja A")
    api.get("/v1/nada", owner).problem(404, "not_found")
    api.get("/v1/colors/" + uuid_v7(), owner).problem(404, "not_found")
    api.delete("/v1/colors/" + uuid_v7(), owner).problem(404, "not_found")
    api.get("/nada").problem(404, "not_found")


def test_a_browser_gets_the_page_of_the_404(api):
    html = "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8"
    reply = api.send("GET", "/nada/<b>", headers={"X-Request-Id": "abc-123", "Accept": html})
    assert reply.status == 404
    assert reply.headers.get("Content-Type").startswith("text/html")
    assert reply.headers.get("Cache-Control") == "no-store"
    assert reply.headers.get("X-Request-Id") == "abc-123"
    text = reply.text()
    assert "Página não encontrada" in text
    assert "<code>abc-123</code>" in text
    # The address goes escaped into the page
    assert "/nada/%3Cb%3E" in text or "&lt;b&gt;" in text
    assert "<b>" not in text
    # HEAD: the same answer without the page; an API client keeps the problem
    head = api.send("HEAD", "/nada", headers={"Accept": html})
    assert head.status == 404
    assert len(head.body) == 0
    api.send("GET", "/nada", headers={"Accept": "application/json"}).problem(404, "not_found")
    api.send("POST", "/nada", headers={"Accept": html}).problem(404, "not_found")


def test_bad_requests(api):
    o = api.signup("Loja A")
    api.get("/v1/colors/abc", o).problem(400, "bad_request")
    assert "nope" in s(api.get("/v1/colors?sort=nope", o).problem(400, "bad_request"), "detail")
    assert "nope" in s(api.get("/v1/colors?nope=1", o).problem(400, "bad_request"), "detail")
    api.get("/v1/colors?page=-1", o).problem(400, "bad_request")
    detail = s(api.send("POST", "/v1/colors", raw="{bad json", token=o.access).problem(400, "bad_request"), "detail")
    assert "JSON" in detail
    api.send("POST", "/v1/colors", raw='{"name": [1]}', token=o.access).problem(400, "bad_request")
    # Only UUID v7 ids are taken
    v4 = str(uuid.uuid4())
    body = api.send("PUT", "/v1/colors/" + v4, raw='{"name": "x"}', token=o.access).problem(400, "bad_request")
    assert "version 7" in s(body, "detail"), json_of(body)
    body = api.post("/v1/colors", {"id": v4, "name": "x"}, o).problem(400, "bad_request")
    assert "version 7" in s(body, "detail"), json_of(body)
    # A missing body
    api.send("POST", "/v1/colors", token=o.access).invalid("entity")


def test_wrong_method_or_type(api):
    owner = api.signup("Loja A")
    api.delete("/v1/colors", owner).problem(405, "method_not_allowed")
    api.send("POST", "/v1/colors", data=b"x", content_type="text/plain", token=owner.access).problem(
        415, "unsupported_media_type"
    )
