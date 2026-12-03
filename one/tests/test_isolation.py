"""
Isolation generated from the routes of the OpenAPI document (09 §5.2), ported from the Go API's
isolation_test.go: company A gets one record of every resource; company B calls every route with a
path parameter with the ids of A and gets 404, every list of B has none of the ids of A, and the
records of A come out as they went in. A route with a path parameter and neither a record of A nor
an entry in NOT_TENANT_SCOPED fails the test, so a new route is covered or excused on purpose.
"""

from datetime import timedelta
from urllib.parse import quote

import pytest

from billing.models import Subscription
from core.audit import now
from fiscal.models import FiscalDocument, FiscalEvent
from tests.conftest import all_of, s, uuid_v7
from tests.test_billing import cycle
from tests.test_finance import category
from tests.test_purchases import purchase_order, supplier
from tests.test_sales import open_cash, sale_body, stocked
from tests.test_services import customer, service_order
from tests.test_utils import services  # noqa: F401 (the fixture)

# The routes with a path parameter that do not name a record of the company
NOT_TENANT_SCOPED = {
    "/v1/auth/invitations/{token}": "the token of the invitation is the key, without a session",
    "/v1/auth/invitations/{token}/accept": "the token of the invitation is the key, without a session",
    "/v1/reports/{id}": "the id of a report of the catalog, the same for every company",
    "/v1/utils/cep/{cep}": "a public lookup",
    "/v1/utils/cnpj/{cnpj}": "a public lookup",
    "/v1/fiscal/cities/{ibge}": "a municipality of the IBGE, the same for every company",
    "/v1/utils/service-codes/{code}": "a code of the national service list, the same for every company",
}
IMAGE = "{image_id}"


def fixtures(api, o) -> dict[str, str]:
    """One record of each resource in the company, by the path of the resource ({id} of
    /v1/colors/{id} is ids["/v1/colors"]), plus the image of the gallery"""
    ids: dict[str, str] = {}
    # Before a second store, so the default warehouse of the stock is the one of the head office
    p = stocked(api, o, "PROD-A", "50")
    ids["/v1/colors"] = api.create(o, "/v1/colors", {"name": "Cor de A"})
    # One more in the trash of A
    gone = api.create(o, "/v1/colors", {"name": "Cor excluída de A"})
    api.delete("/v1/colors/" + gone, o).expect(204)
    ids["trash"] = gone
    ids["/v1/brands"] = api.create(o, "/v1/brands", {"name": "Marca de A", "models": [{"name": "Modelo de A"}]})
    ids["/v1/units"] = api.create(o, "/v1/units", {"code": "DZA", "description": "Dúzia de A"})
    store = api.create(o, "/v1/stores", {"name": "Filial de A"})
    ids["/v1/stores"] = store
    ids["/v1/warehouses"] = api.create(o, "/v1/warehouses", {"storeId": store, "code": "DA", "name": "Depósito de A"})
    ids["/v1/cost-centers"] = api.create(o, "/v1/cost-centers", {"code": "CCA", "name": "Centro de A"})
    bank = api.create(o, "/v1/financial-accounts", {"name": "Banco de A", "kind": "checking", "openingBalance": "1000"})
    ids["/v1/financial-accounts"] = bank
    income = s(api.get("/v1/financial-categories?code=1", o).expect(200), "[0].id")
    ids["/v1/financial-categories"] = api.create(
        o,
        "/v1/financial-categories",
        {"code": "1.98", "name": "Receita de A", "kind": "income", "parentId": income},
    )
    ids["/v1/payment-methods"] = api.create(
        o, "/v1/payment-methods", {"name": "Vale de A", "kind": "voucher", "financialAccountId": bank}
    )
    ids["/v1/payment-terms"] = api.create(
        o, "/v1/payment-terms", {"name": "15 dias de A", "installments": [{"days": 15, "percent": "100"}]}
    )
    ids["/v1/service-order-questions"] = api.create(o, "/v1/service-order-questions", {"question": "Pergunta de A"})
    ids["/v1/contract-templates"] = api.create(
        o, "/v1/contract-templates", {"kind": "sale", "name": "Contrato de A", "body": "Texto de A"}
    )
    product_category = api.create(o, "/v1/product-categories", {"name": "Categoria de A"})
    api.upload("PUT", f"/v1/product-categories/{product_category}/image", o, "c.png").expect(200)
    ids["/v1/product-categories"] = product_category
    api.upload("PUT", f"/v1/products/{p}/image", o, "p.png").expect(200)
    ids[IMAGE] = s(api.upload("POST", f"/v1/products/{p}/images", o, "g.png").expect(201), "id")
    ids["/v1/products"] = p
    partner = customer(api, o)
    ids["/v1/partners"] = partner
    role = {"code": "papel_de_a", "name": "Papel de A", "permissionCodes": ["colors.read"]}
    ids["/v1/roles"] = s(api.post("/v1/roles", role, o).expect(201), "id")
    seller = api.member(o, "seller")
    ids["/v1/users"] = api.member_id(o, seller.email)
    api.invite(o, "convidado-a@e2e.test", "seller")
    ids["/v1/users/invitations"] = s(api.get("/v1/users/invitations?status=pending", o).expect(200), "[0].id")
    ids["/v1/auth/sessions"] = s(api.get("/v1/auth/sessions", o).expect(200), "[0].familyId")
    sup = supplier(api, o)
    warehouse = s(api.get("/v1/warehouses?isDefault=true&storeId=" + api.store(o), o).expect(200), "[0].id")
    one = [{"productId": p, "quantity": "1", "unitCost": "10"}]
    ids["/v1/purchase-orders"] = api.create(o, "/v1/purchase-orders", purchase_order(sup, api.store(o), one))
    ids["/v1/purchase-receipts"] = api.create(
        o, "/v1/purchase-receipts", {"supplierId": sup, "warehouseId": warehouse, "items": one}
    )
    ids["/v1/sales-orders"] = api.create(o, "/v1/sales-orders", sale_body(api, o, [{"productId": p, "quantity": "1"}]))
    ids["/v1/service-orders"] = api.create(o, "/v1/service-orders", service_order(api, o, partner, []))
    title = api.create(
        o,
        "/v1/financial-titles",
        {
            "kind": "payable",
            "description": "Conta de A",
            "categoryId": category(api, o, "2.05"),
            "totalAmount": "100",
        },
    )
    ids["/v1/financial-titles"] = title
    ids["/v1/financial-installments"] = s(api.get("/v1/financial-titles/" + title, o).expect(200), "installments[0].id")
    transaction = {
        "accountId": bank,
        "direction": "debit",
        "amount": "10",
        "description": "Lançamento de A",
        "categoryId": category(api, o, "2.06"),
    }
    ids["/v1/financial-transactions"] = s(api.post("/v1/financial-transactions", transaction, o).expect(201), "id")
    other = api.create(o, "/v1/financial-accounts", {"name": "Poupança de A", "kind": "savings"})
    ids["/v1/financial-transfers"] = api.create(
        o, "/v1/financial-transfers", {"fromAccountId": bank, "toAccountId": other, "amount": "1"}
    )
    ids["/v1/inventory-counts"] = api.create(o, "/v1/inventory-counts", {"warehouseId": warehouse, "scope": "full"})
    to = api.create(o, "/v1/warehouses", {"storeId": api.store(o), "code": "DB", "name": "Vitrine de A"})
    ids["/v1/stock/transfers"] = api.create(
        o,
        "/v1/stock/transfers",
        {"fromWarehouseId": warehouse, "toWarehouseId": to, "items": [{"productId": p, "quantity": "1"}]},
    )
    ids["/v1/stock/movements"] = s(api.get("/v1/stock/movements?productId=" + p, o).expect(200), "[0].id")
    ids["/v1/cash-sessions"] = open_cash(api, o, "10")
    device = api.put("/v1/sync/devices/" + uuid_v7(), {"platform": "android", "pending": 1}, o).expect(201)
    ids["/v1/sync/devices"] = device["id"]
    # An invoice of A: its trial near the end
    Subscription.objects.filter(company_id=o.company_id).update(trial_ends_at=now() + timedelta(days=1))
    cycle(api, o.company_id, now())
    ids["/v1/billing/invoices"] = s(api.get("/v1/billing/invoices", o).expect(200), "[0].id")
    ids["/v1/support/tickets"] = api.create(
        o, "/v1/support/tickets", {"subject": "Chamado de A", "category": "question", "body": "Mensagem de A"}
    )
    # An authorized NFS-e of A, made in the table (issuing it needs the ACBr API)
    order = ids["/v1/service-orders"]
    ids["/v1/fiscal-documents"] = str(
        FiscalDocument.objects.create(
            tenant_id=o.company_id,
            id=uuid_v7(),
            kind="nfse",
            environment="homologacao",
            source_type="service_order",
            source_id=order,
            source_code="OS-A",
            status="authorized",
            acbr_id="nfse-a",
            amount="10",
            request={},
            created_at=now(),
        ).id
    )
    ids["/v1/fiscal-events"] = str(
        FiscalEvent.objects.create(
            tenant_id=o.company_id,
            id=uuid_v7(),
            kind="inutilization",
            environment="homologacao",
            series=1,
            number_start=1,
            number_end=1,
            year=2026,
            text="Número pulado na emissão",
            status="registered",
            acbr_id="inut-a",
            created_at=now(),
        ).id
    )
    return ids


def body_for(method: str, path: str):
    """A body that passes the validation of the route, so the answer is about the record"""
    last = path.rsplit("/", 1)[1]
    if method in ("GET", "DELETE"):
        return None
    if last == "signature":
        return ("file", "kind", "technician")
    if path.endswith("/image") or last in ("images", "attachments"):
        return ("file",)
    if path.startswith("/v1/inventory-counts/") and last == "items":
        return {"items": [{"productId": uuid_v7(), "countedQuantity": "1"}]}
    return {
        "cancel": {"reason": "Isolamento"},
        "status": {"status": "diagnosing"},
        "approval": {"approved": True},
        "assign": {"technicianId": uuid_v7()},
        "items": {"items": [], "equipments": []},
        "equipments": {"items": [], "equipments": []},
        "order": {"imageIds": []},
        "close": {"closingAmountDeclared": "0"},
        "supply": {"amount": "1"},
        "withdrawal": {"amount": "1"},
        "settle": {"accountId": uuid_v7()},
        "complete": {"solution": "Isolamento", "payments": []},
        "deliver": {"solution": "Isolamento", "payments": []},
        "messages": {"body": "Isolamento"},
    }.get(last, "null")


def call(api, method: str, path: str, body, session):
    if isinstance(body, tuple):
        return api.upload(method, path, session, "x.png", *body[1:])
    if body == "null":
        return api.send(method, path, raw="null", token=session.access)
    return api.send(method, path, body, token=session.access)


@pytest.mark.usefixtures("services")
def test_isolation_of_every_route_of_the_openapi(api):
    a = api.signup("Loja A")
    ids = fixtures(api, a)
    b = api.signup("Loja B")
    ids_of_a = [i for i in ids.values() if i]

    def leaks(text: str) -> str:
        return next((i for i in ids_of_a if i in text), "")

    # What A has before B calls anything
    snapshot = {}
    for base, id_ in ids.items():
        if base.startswith("/v1/"):
            reply = api.get(f"{base}/{id_}", a)
            if reply.status == 200:
                snapshot[f"{base}/{id_}"] = reply.json()
    paths = api.get("/openapi/v1.json").expect(200)["paths"]
    routes = sorted(paths)
    errors = []

    # 1. The lists of B: none has an id of A (whatever the status of a list that wants a filter)
    for path in routes:
        if "{" in path or not path.startswith("/v1/") or "get" not in paths[path]:
            continue
        reply = api.get(path, b)
        assert reply.status < 500, (path, reply.status, reply.text())
        if leak := leaks(reply.text()):
            errors.append(f"GET {path} with the token of B shows {leak} of A")
    # The lookups by the codes of A
    name = s(api.get("/v1/partners/" + ids["/v1/partners"], a).expect(200), "name")
    api.get("/v1/partners?q=" + quote(name), b).expect(200)
    api.get("/v1/products/lookup?code=PROD-A", b).expect(404)
    api.get("/v1/cash-sessions/current?storeId=" + api.store(a), b).expect(404)

    # 2. Every route with a path parameter, with the ids of A: 404; the PUT of a record last, as
    # it is an upsert that makes B a record of its own with the same id
    puts, covered = [], 0
    for path in routes:
        if "{" not in path or path in NOT_TENANT_SCOPED:
            continue
        # The platform takes no token of a company at all (test_platform)
        if path.startswith("/v1/platform/"):
            continue
        start = path.index("/{")
        base = path[:start]
        if base not in ids:
            errors.append(f"{path}: no record of A for {base}; add it to fixtures or to NOT_TENANT_SCOPED")
            continue
        parameter = path[start + 1 : path.index("}") + 1]
        concrete = path.replace(parameter, ids[base], 1).replace(IMAGE, ids[IMAGE], 1)
        # An attachment of no one: the order of A is what B must not reach
        concrete = concrete.replace("{attachment_id}", uuid_v7(), 1).replace("{attachmentId}", uuid_v7(), 1)
        for method in ("get", "post", "put", "patch", "delete"):
            if method not in paths[path]:
                continue
            upper = method.upper()
            if upper == "PUT" and path.endswith("/{id}"):
                puts.append(concrete)
                continue
            covered += 1
            reply = call(api, upper, concrete, body_for(upper, path), b)
            if reply.status != 404:
                errors.append(f"{upper} {path} with the token of B: {reply.status}, want 404: {reply.text()[:200]}")
            elif leak := leaks(reply.text()):
                errors.append(f"{upper} {path} with the token of B shows {leak} of A")
    assert covered > 100, covered
    # The body is the record of A itself: where it names no other record of A, B gets a record of
    # its own with the same id (201); where it does, those are not found in B (422)
    statuses: dict[int, int] = {}
    for path in puts:
        reply = api.send("PUT", path, snapshot.get(path, {}), token=b.access)
        statuses[reply.status] = statuses.get(reply.status, 0) + 1
        if reply.status == 201:
            api.get(path, b).expect(200)
        elif reply.status in (404, 409, 422):
            if leak := leaks(reply.text()):
                errors.append(f"PUT {path} with the token of B shows {leak} of A")
        else:
            errors.append(f"PUT {path} with the token of B: {reply.status}: {reply.text()[:200]}")
    assert errors == []

    # 3. The records of A are as they were
    for path, before in snapshot.items():
        assert api.get(path, a).expect(200) == before, path
    api.get(f"/v1/colors/{ids['trash']}/revisions", a).expect(200)
    assert ids["trash"] in all_of(api.get("/v1/colors/trash", a).expect(200), "data.id")
