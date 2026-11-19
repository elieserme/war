"""The OpenAPI document and its page, and the health checks; ported from the Go API's docs_test.go"""

import re

from django.urls import get_resolver
from django.urls.resolvers import URLPattern, URLResolver
from rest_framework.views import APIView

from tests.conftest import at, json_of

METHODS = ("get", "post", "put", "patch", "delete")


def test_the_document_has_the_routes_and_their_schemas(api):
    doc = api.get("/openapi/v1.json").expect(200)
    assert doc["servers"] == [{"url": "/"}]
    paths = doc["paths"]
    for path in (
        "/v1/auth/signin",
        "/v1/colors",
        "/v1/colors/{id}",
        "/v1/brands/{id}/revisions",
        "/v1/users/{id}",
        "/v1/permissions",
        "/v1/product-categories/tree",
        "/v1/products/{id}/images/order",
        "/v1/partners/lookup",
        "/v1/stock/balances",
        "/v1/stock/movements/{id}/reverse",
        "/v1/stock/transfers/{id}/complete",
        "/v1/inventory-counts/{id}/items",
        "/v1/financial-accounts/{id}/statement",
        "/v1/financial-titles/{id}",
        "/v1/financial-installments/settle-batch",
        "/v1/financial-transactions/{id}/reverse",
        "/v1/financial-transfers",
        "/v1/purchase-orders/{id}/receive",
        "/v1/purchase-receipts/{id}/confirm",
        "/v1/sales-orders/{id}/complete",
        "/v1/sales-orders/calculate",
        "/v1/cash-sessions/{id}/close",
        "/v1/cash-sessions/current",
        "/v1/service-orders/{id}/deliver",
        "/v1/service-orders/board",
        "/v1/partners/{id}/summary",
        "/v1/reports/{id}",
        "/v1/dashboard/summary",
    ):
        assert isinstance(paths.get(path), dict), path
    assert paths["/v1/auth/signin"]["post"]["security"] == []
    assert paths["/v1/colors"]["get"]["security"] == [{"Bearer": []}]
    schemas = doc["components"]["schemas"]
    assert at(schemas, "Brand.properties.models") is not None
    assert at(schemas, "FinancialTitleInput.properties.paymentTermId") is not None
    assert at(schemas, "AuthResponse.properties.accessToken") is not None
    assert isinstance(at(schemas, "SignInRequest.properties.tenantId.description"), str)
    # Every reference points at a schema of the document
    for name in re.findall(r'"#/components/schemas/([^"]+)"', json_of(doc)):
        assert isinstance(schemas.get(name), dict), name
    page = api.get("/docs")
    assert page.status == 200
    assert "/openapi/v1.json" in page.text()


def routes(patterns, prefix=""):
    for p in patterns:
        if isinstance(p, URLResolver):
            yield from routes(p.url_patterns, prefix + str(p.pattern))
        elif isinstance(p, URLPattern):
            yield prefix + str(p.pattern), p.callback


def test_every_operation_of_the_api_is_in_the_document(api):
    """Each method of each view of the URLs, so a new route never misses the document"""
    doc = api.get("/openapi/v1.json").expect(200)
    documented = {(method, re.sub(r"\{\w+\}", "{}", path)) for path, item in doc["paths"].items() for method in item}
    served = set()
    for route, callback in routes(get_resolver().url_patterns):
        view = getattr(callback, "view_class", None)
        if view is None or not issubclass(view, APIView) or not route.startswith(("v1/", "health")):
            continue
        path = "/" + re.sub(r"<(?:\w+:)?\w+>", "{}", route)
        served |= {(m, path) for m in METHODS if hasattr(view, m)}
    assert served - documented == set()
    assert len(served) >= 349


def test_health(api):
    assert api.get("/health/live").expect(200) == {"status": "UP", "checks": []}
    ready = api.get("/health/ready").expect(200)
    assert ready["status"] == "UP"
    assert ready["checks"][0]["name"] == "Database connections health check"


def test_the_document_is_generated_once_by_concurrent_threads(monkeypatch):
    """gthread workers: the first requests of a process may ask for it together"""
    from concurrent.futures import ThreadPoolExecutor

    from core import openapi

    calls = []
    real = openapi._generate

    def counted():
        calls.append(1)
        return real()

    monkeypatch.setattr(openapi, "_DOCUMENT", [])
    monkeypatch.setattr(openapi, "_generate", counted)
    with ThreadPoolExecutor(8) as pool:
        documents = list(pool.map(lambda _: openapi.rendered(), range(8)))
    assert len(calls) == 1
    assert len(set(documents)) == 1
