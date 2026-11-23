"""
The NFS-e of a service order (docs/11 §4, §6): issued, followed by the job, downloaded and
cancelled, ported from the Go API's fiscal_documents_test.go
"""

from __future__ import annotations

from datetime import timedelta

from core.audit import now
from fiscal.documents import poll
from fiscal.models import FiscalDocument
from tests import test_fiscal
from tests.conftest import at, s
from tests.test_fiscal import fiscal_company, upload
from tests.test_services import SO, act, customer, labor, move_to, part, service_order

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake


def nfse_company(api, o) -> None:
    """A company ready for the NFS-e: the registration, the certificate and the settings of the service"""
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    upload(api, o, "senha").expect(200)
    api.put("/v1/fiscal/settings", {"nfse": {"enabled": True, "nationalCode": "14.01.01", "issRate": "2"}}, o).expect(
        200
    )


def completed_order(api, o) -> tuple[str, str]:
    """An order of a customer with CPF and address: a part (50) and 1.5 h of labor (120), 17 of
    discount, completed"""
    body = {
        "personType": "individual",
        "name": "Carlos Souza",
        "document": "52998224725",
        "email": "carlos@cliente.com.br",
        "phone": "11988887777",
        "addresses": [
            {
                "street": "Rua Augusta",
                "number": "500",
                "district": "Consolação",
                "city": "São Paulo",
                "cityIbgeCode": "3550308",
                "state": "SP",
                "zipCode": "01304000",
            }
        ],
    }
    buyer = api.create(o, "/v1/partners", body)
    order = service_order(
        api, o, buyer, [{"productId": part(api, o), "quantity": "1"}, {"productId": labor(api, o), "quantity": "1.5"}]
    )
    order["discountAmount"] = "17"
    id_ = api.create(o, SO, order)
    move_to(api, o, id_, "in_progress", 200)
    done = act(api, o, id_, "complete", {"solution": "Troca da tela"}).expect(200)
    return id_, s(done, "code")


def test_an_nfse_is_issued_from_a_completed_service_order(api, fake):
    o = api.signup("Loja A")
    id_, code = completed_order(api, o)
    issue = f"{SO}/{id_}/nfse"
    # Not ready: the NFS-e is off
    api.post(issue, {}, o).problem(422, "fiscal_not_ready")
    nfse_company(api, o)
    doc = api.post(issue, {}, o).expect(202)
    assert s(doc, "status") == "pending"
    assert s(doc, "kind") == "nfse"
    assert s(doc, "sourceCode") == code
    assert s(doc, "customerName") == "Carlos Souza"
    # 120 of services less their share of the discount: 17 × 120/170 = 12
    assert s(doc, "amount") == "108.00"
    doc_id = s(doc, "id")
    # The DPS: the referencia, the services, the tomador with CPF and address
    dps = fake.sent[-1]
    assert dps["referencia"] == doc_id
    assert dps["ambiente"] == "homologacao"
    assert dps["provedor"] == "padrao"
    assert at(dps, "infDPS.valores.vServPrest.vServ") == 120
    assert at(dps, "infDPS.valores.vDescCondIncond.vDescIncond") == 12
    assert at(dps, "infDPS.valores.trib.tribMun") == {"pAliq": 2, "tpRetISSQN": 1, "tribISSQN": 1}
    assert at(dps, "infDPS.serv.cServ.cTribNac") == "140101"
    description = at(dps, "infDPS.serv.cServ.xDescServ")
    assert "1.5 x Mão de obra" in description and "Celular X10, série SN-123" in description, description
    assert "Tela" not in description
    assert at(dps, "infDPS.prest.CNPJ") == o.company_id
    assert at(dps, "infDPS.toma.CPF") == "52998224725"
    assert at(dps, "infDPS.toma.end.endNac.cMun") == "3550308"
    assert at(dps, "infDPS.toma.end.nro") == "500"
    # One live NFS-e per order
    api.post(issue, {}, o).problem(409, "fiscal_document_exists")
    # The job follows it: authorized, its XML in the storage
    poll(now() + timedelta(minutes=1))
    authorized = api.get(f"/v1/fiscal-documents/{doc_id}", o).expect(200)
    assert s(authorized, "status") == "authorized"
    assert s(authorized, "number") == "101"
    assert s(authorized, "verificationCode") == "ABC123"
    assert at(authorized, "authorizedAt") is not None
    assert FiscalDocument.objects.get(id=doc_id).xml_path
    # The list of the order, the files, the e-mail
    assert len(api.get(f"/v1/fiscal-documents?sourceId={id_}", o).expect(200)) == 1
    assert s(api.get(f"/v1/fiscal-documents/{doc_id}/pdf", o).expect(200), "fileName") == "nfse-101.pdf"
    assert FiscalDocument.objects.get(id=doc_id).pdf_path
    api.post(f"/v1/fiscal-documents/{doc_id}/email", {"emails": ["x"]}, o).invalid("emails[0]")
    api.post(f"/v1/fiscal-documents/{doc_id}/email", {}, o).expect(204)
    assert fake.emails == 1
    # The cancellation: the reason, a refusal of the prefecture, then cancelled
    cancel = f"/v1/fiscal-documents/{doc_id}/cancel"
    api.post(cancel, {"reason": "erro"}, o).invalid("reason")
    api.post(cancel, {"reason": "Pode recusar este pedido"}, o).problem(422, "fiscal_rejected")
    assert s(api.get(f"/v1/fiscal-documents/{doc_id}", o).expect(200), "status") == "authorized"
    assert s(api.post(cancel, {"reason": "Serviço lançado em duplicidade"}, o).expect(200), "status") == "cancelling"
    refreshed = api.post(f"/v1/fiscal-documents/{doc_id}/refresh", {}, o).expect(200)
    assert s(refreshed, "status") == "cancelled"
    assert s(refreshed, "cancelReason") == "Serviço lançado em duplicidade"
    # Cancelled, the order has its NFS-e issued again
    assert s(api.post(issue, {}, o).expect(202), "status") == "pending"


def test_a_refused_nfse_is_an_error_and_issued_again(api, fake):
    o = api.signup("Loja A")
    nfse_company(api, o)
    id_, _ = completed_order(api, o)
    open_ = api.create(o, SO, service_order(api, o, customer(api, o), []))
    api.post(f"{SO}/{open_}/nfse", {}, o).problem(409, "invalid_status")
    # Refused by the ACBr API: an error with its message, and nothing live
    api.put("/v1/fiscal/settings", {"nfse": {"nationalCode": "99.01.01"}}, o).expect(200)
    refused = api.post(f"{SO}/{id_}/nfse", {}, o).expect(202)
    assert s(refused, "status") == "error"
    assert s(refused, "messages[0].description") == "Código de tributação nacional inexistente"
    api.put("/v1/fiscal/settings", {"nfse": {"nationalCode": "140101"}}, o).expect(200)
    again = api.post(f"{SO}/{id_}/nfse", {}, o).expect(202)
    assert s(again, "status") == "pending"
    # Without an answer in 24 h, an error
    fake.stuck = True
    poll(now() + timedelta(hours=1))
    assert s(api.get(f"/v1/fiscal-documents/{s(again, 'id')}", o).expect(200), "status") == "pending"
    poll(now() + timedelta(hours=25))
    late = api.get(f"/v1/fiscal-documents/{s(again, 'id')}", o).expect(200)
    assert s(late, "status") == "error"
    assert s(late, "messages[0].code") == "timeout"
    # The list by status
    assert len(api.get("/v1/fiscal-documents?status=error", o).expect(200)) == 2
    api.get("/v1/fiscal-documents?status=nope", o).invalid("status")
