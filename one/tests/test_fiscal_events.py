"""
The events of the NF-e (docs/11 §11.4): the carta de correção and the inutilização of numbers, ported
from the Go API's fiscal_events_test.go
"""

from __future__ import annotations

from datetime import timedelta

from core.audit import now
from fiscal.documents import poll
from fiscal.models import FiscalDocument, FiscalEvent
from tests import test_fiscal
from tests.conftest import at, s, uuid_v7
from tests.test_fiscal_nfe import buyer, fiscal_product, nfe_company
from tests.test_sales import method_id, open_cash, sale_body

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake


def test_the_corrections_and_the_inutilizations_of_the_nfe(api, fake):
    o = api.signup("Loja A")
    open_cash(api, o, "0")
    nfe_company(api, o)
    customer = buyer(api, o, "SP")
    good = fiscal_product(api, o, "BOM", "10", "85444200")
    wrong = fiscal_product(api, o, "ERR", "10", "99999999")

    def nfe(product: str) -> dict:
        body = sale_body(api, o, [{"productId": product, "quantity": "1"}])
        body |= {"customerId": customer, "complete": True}
        body["payments"] = [{"paymentMethodId": method_id(api, o, "pix"), "amount": "10.00"}]
        return api.post(f"/v1/sales-orders/{api.create(o, '/v1/sales-orders', body)}/nfe", {}, o).expect(202)

    def tick() -> None:
        poll(now() + timedelta(minutes=1))

    first = s(nfe(good), "id")
    tick()
    pending = s(nfe(good), "id")
    correction = f"/v1/fiscal-documents/{first}/correction"
    text = "Onde se lê Rua do Ouvidor, leia-se Rua do Ouvidor, 50, fundos."

    # The text, the status, the kind
    api.post(correction, {"text": "Curto demais"}, o).invalid("text")
    api.post(correction, {"text": "Primeira linha da correção\nsegunda linha"}, o).invalid("text")
    api.post(f"/v1/fiscal-documents/{pending}/correction", {"text": text}, o).problem(409, "invalid_status")
    nfse = FiscalDocument.objects.create(
        tenant_id=o.company_id,
        id=uuid_v7(),
        kind="nfse",
        environment="homologacao",
        source_type="service_order",
        source_id=uuid_v7(),
        source_code="OS-1",
        status="authorized",
        amount="10",
        request={},
        created_at=now(),
    )
    api.post(f"/v1/fiscal-documents/{nfse.id}/correction", {"text": text}, o).problem(422, "fiscal_correction_nfse")
    seller = api.member(o, "seller")
    api.post(correction, {"text": text}, seller).problem(403, "forbidden")

    # Sent: pending, then registered by the job, with its PDF
    doc = api.post(correction, {"text": text}, o).expect(200)
    assert s(doc, "corrections[0].status") == "pending"
    assert at(doc, "corrections[0].sequence") == 1
    assert fake.sent[-1] == {"correcao": text}
    tick()
    doc = api.get(f"/v1/fiscal-documents/{first}", o).expect(200)
    assert s(doc, "corrections[0].status") == "registered"
    assert s(doc, "corrections[0].protocol") == "135260000000001"
    event = s(doc, "corrections[0].id")
    assert s(api.get(f"/v1/fiscal-events/{event}/pdf", o).expect(200), "fileName") == "cce-1.pdf"
    # Refused by the SEFAZ: kept as rejected
    api.post(correction, {"text": "Correção que a SEFAZ vai recusar agora"}, o).problem(422, "fiscal_rejected")
    doc = api.get(f"/v1/fiscal-documents/{first}", o).expect(200)
    assert s(doc, "corrections[1].status") == "rejected"
    assert s(doc, "corrections[1].messages[0].code") == "573"
    api.get(f"/v1/fiscal-events/{s(doc, 'corrections[1].id')}/pdf", o).problem(409, "invalid_status")
    # Up to 20
    old = now() - timedelta(days=40)
    FiscalEvent.objects.bulk_create(
        FiscalEvent(
            tenant_id=o.company_id,
            id=uuid_v7(),
            kind="correction",
            environment="homologacao",
            document_id=first,
            sequence=n,
            text="Outra correção da nota",
            status="registered",
            created_at=old,
        )
        for n in range(2, 21)
    )
    api.post(correction, {"text": text}, o).problem(422, "fiscal_correction_limit")

    # The inutilização: numbers the numbering passed, without a live NF-e
    rejected = nfe(wrong)
    assert s(rejected, "status") == "rejected"
    assert s(rejected, "number") == "3"

    def inutilize(start: int, end: int, reason: str, session=o):
        return api.post("/v1/fiscal/inutilizations", {"start": start, "end": end, "reason": reason}, session)

    reason = "Número pulado por falha na emissão"
    inutilize(2, 3, reason).invalid("start")
    inutilize(3, 4, reason).invalid("end")
    inutilize(3, 1003, reason).invalid("end")
    inutilize(3, 3, "Curto").invalid("reason")
    inutilize(3, 3, reason, seller).problem(403, "forbidden")
    done = inutilize(3, 3, reason).expect(201)
    assert s(done, "status") == "pending"
    assert fake.sent[-1] == {
        "ambiente": "homologacao",
        "cnpj": o.company_id,
        "ano": now().year % 100,
        "serie": 1,
        "numero_inicial": 3,
        "numero_final": 3,
        "justificativa": reason,
    }
    inutilize(3, 3, reason).invalid("start")
    tick()
    listed = api.get("/v1/fiscal/inutilizations", o).expect(200)
    assert s(listed, "[0].status") == "registered"
    assert at(listed, "[0].start") == 3
    file = api.get(f"/v1/fiscal-events/{s(listed, '[0].id')}/xml", o).expect(200)
    assert s(file, "fileName") == "inutilizacao-3-3.xml"
    # The number inutilized is not given again
    assert s(nfe(good), "number") == "4"
    # Refused by the SEFAZ: the numbers stay free
    assert s(nfe(wrong), "number") == "5"
    inutilize(5, 5, "Inutilização que a SEFAZ vai recusar").problem(422, "fiscal_rejected")
    inutilize(5, 5, reason).expect(201)
    assert len(api.get("/v1/fiscal/inutilizations", o).expect(200)) == 3

    # The events count in the notas of the month: 5 NF-e, 1 NFS-e, 2 corrections and 3
    # inutilizações (the 19 corrections of 40 days ago do not)
    assert at(api.get("/v1/billing/subscription", o).expect(200), "usage.fiscalDocuments") == 11
    # Of another company: not found
    b = api.signup("Loja B")
    api.post(correction, {"text": text}, b).problem(404, "not_found")
    api.get(f"/v1/fiscal-events/{event}/pdf", b).problem(404, "not_found")
