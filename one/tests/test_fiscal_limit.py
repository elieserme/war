"""
The notas a month of the plan (docs/11 §11.3): every nota created in the month counts, a refused one
too; at the limit 409 plan_limit; the notas of the month before do not count. Ported from the Go
API's fiscal_limit_test.go.
"""

from __future__ import annotations

from datetime import timedelta

from django.db.models import F

from fiscal.models import FiscalDocument
from tests import test_fiscal
from tests.conftest import at, operator, s, unique
from tests.test_fiscal_documents import nfse_company
from tests.test_services import SO, act, labor, move_to, service_order

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake


def test_the_plan_limits_the_notas_of_the_month(api, fake):
    op, _ = operator(api)
    body = {"code": "e2e-" + unique(), "name": "Notas", "price": "29.90", "maxFiscalDocuments": 0}
    api.post("/v1/platform/plans", body, op).invalid("maxFiscalDocuments")
    body["maxFiscalDocuments"] = 2
    plan = api.post("/v1/platform/plans", body, op).expect(201)
    assert at(plan, "maxFiscalDocuments") == 2
    o = api.signup("Loja A")
    api.post(f"/v1/platform/companies/{o.company_id}/subscription/plan", {"planId": s(plan, "id")}, op).expect(200)
    sub = api.get("/v1/billing/subscription", o).expect(200)
    assert at(sub, "plan.maxFiscalDocuments") == 2
    assert at(sub, "usage.fiscalDocuments") == 0

    nfse_company(api, o)
    address = {
        "street": "Rua Augusta",
        "number": "500",
        "district": "Consolação",
        "city": "São Paulo",
        "cityIbgeCode": "3550308",
        "state": "SP",
        "zipCode": "01304000",
    }
    customer = api.create(
        o,
        "/v1/partners",
        {"personType": "individual", "name": "Carlos Souza", "document": "52998224725", "addresses": [address]},
    )
    work = labor(api, o)

    def order() -> str:
        id_ = api.create(o, SO, service_order(api, o, customer, [{"productId": work, "quantity": "1"}]))
        move_to(api, o, id_, "in_progress", 200)
        act(api, o, id_, "complete", {"solution": "Feito"}).expect(200)
        return id_

    first, second, third = order(), order(), order()
    api.post(f"{SO}/{first}/nfse", {}, o).expect(202)
    # Refused by the ACBr API: it is spent too
    api.put("/v1/fiscal/settings", {"nfse": {"nationalCode": "99.01.01"}}, o).expect(200)
    assert s(api.post(f"{SO}/{second}/nfse", {}, o).expect(202), "status") == "error"
    api.put("/v1/fiscal/settings", {"nfse": {"nationalCode": "14.01.01"}}, o).expect(200)
    assert at(api.get("/v1/billing/subscription", o).expect(200), "usage.fiscalDocuments") == 2
    limit = api.post(f"{SO}/{third}/nfse", {}, o).problem(409, "plan_limit")
    assert s(limit, "detail") == "O plano Notas permite 2 notas por mês. Troque de plano em Configurações > Assinatura."
    api.post(f"{SO}/{second}/nfse", {}, o).problem(409, "plan_limit")
    # Reading them again does not count
    listed = api.get(f"/v1/fiscal-documents?sourceId={first}", o).expect(200)
    api.post(f"/v1/fiscal-documents/{s(listed, '[0].id')}/refresh", {}, o).expect(200)

    # The notas of the month before do not count
    FiscalDocument.objects.filter(tenant_id=o.company_id).update(created_at=F("created_at") - timedelta(days=40))
    assert at(api.get("/v1/billing/subscription", o).expect(200), "usage.fiscalDocuments") == 0
    api.post(f"{SO}/{third}/nfse", {}, o).expect(202)
    assert at(api.get("/v1/billing/subscription", o).expect(200), "usage.fiscalDocuments") == 1
