"""
The NFS-e of the subscriptions (docs/11 §8): decisao.net, its settings and certificate kept by the
operators, issues the NFS-e of a paid invoice to the company. Ported from the Go API's
fiscal_platform_test.go.
"""

from __future__ import annotations

from datetime import timedelta

from core.audit import now
from fiscal.documents import poll
from tests import test_fiscal
from tests.conftest import at, file_form, operator
from tests.test_billing import cycle, instant
from tests.test_fiscal import PFX, fiscal_company

# The fake ACBr API of test_fiscal.py
fake = test_fiscal.fake

# The issuer of the tests (another root than the "outro" certificate of the fake)
DECISAO = "11444777000161"


def certificate(api, op, password: str):
    body, kind = file_form(PFX, "a1.pfx", "application/x-pkcs12", "password", password)
    return api.send("PUT", "/v1/platform/fiscal/certificate", data=body, content_type=kind, token=op.access)


def test_the_platform_issues_the_nfse_of_a_paid_invoice(api, fake):
    op, _ = operator(api)
    o = api.signup("Loja Assinante")
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    end = instant(api.get("/v1/billing/subscription", o).expect(200)["trialEndsAt"])
    cycle(api, o.company_id, end - timedelta(days=5) + timedelta(hours=1))
    invoices = api.get("/v1/billing/invoices", o).expect(200)
    first = invoices[0]["id"]
    assert invoices[0]["nfse"] is None

    # Admin › Fiscal: only operators; what the issuer lacks
    api.get("/v1/platform/fiscal/settings", o).problem(401, "token_invalid")
    settings = api.get("/v1/platform/fiscal/settings", op).expect(200)
    assert settings["missing"] == [
        "cnpj",
        "legalName",
        "email",
        "address",
        "municipalRegistration",
        "nationalCode",
        "certificate",
    ]
    assert settings["nfse"]["description"] == "Licença de uso do software decisao.net (SaaS)"
    api.put("/v1/platform/fiscal/settings", {"cnpj": "11444777000100"}, op).invalid("cnpj")
    # Paid before the emission is on: no NFS-e (the operator issues it later)
    api.post(f"/v1/platform/invoices/{first}/mark-paid", {"note": "Pix na conta"}, op).expect(200)
    assert api.get(f"/v1/billing/invoices/{first}", o).expect(200)["nfse"] is None
    api.post(f"/v1/platform/invoices/{first}/nfse", {}, op).problem(422, "fiscal_not_ready")
    issuer = {
        "cnpj": "11.444.777/0001-61",
        "legalName": "Decisão Sistemas Ltda",
        "tradeName": "decisao.net",
        "municipalRegistration": "99887",
        "taxRegime": "simples_nacional",
        "email": "fiscal@decisao.net",
        "address": {
            "zipCode": "01310-100",
            "street": "Avenida Paulista",
            "number": "1000",
            "district": "Bela Vista",
            "city": "São Paulo",
            "cityIbgeCode": "3550308",
            "state": "SP",
        },
        "nfse": {"enabled": True, "nationalCode": "01.05.01", "issRate": "2"},
    }
    settings = api.put("/v1/platform/fiscal/settings", issuer, op).expect(200)
    assert settings["cnpj"] == DECISAO
    assert settings["missing"] == ["certificate"]
    assert settings["syncedAt"] is not None
    assert fake.empresas[DECISAO]["nome_razao_social"] == "Decisão Sistemas Ltda"
    assert fake.nfse[DECISAO]["regTrib"] == {"opSimpNac": 3, "regApTribSN": 1, "regEspTrib": 0}
    api.put("/v1/platform/fiscal/settings", {"nfse": {"environment": "producao"}}, op).invalid("confirmProduction")
    # The certificate of decisao.net: another CNPJ is refused, its own kept
    certificate(api, op, "outro").invalid("file")
    cert = certificate(api, op, "senha").expect(200)
    assert cert["certificate"]["cnpj"] == DECISAO
    assert cert["missing"] == []
    assert DECISAO in fake.certs
    # With the certificate, the CNPJ stays
    api.put("/v1/platform/fiscal/settings", {"cnpj": "11222333000181"}, op).invalid("cnpj")

    # The invoice paid before: issued by the operator, sent at once
    doc = api.post(f"/v1/platform/invoices/{first}/nfse", {}, op).expect(202)
    assert doc["status"] == "pending"
    assert doc["sourceType"] == "invoice"
    assert doc["companyId"] == o.company_id
    assert doc["amount"] == "79.90"
    dps = fake.sent[-1]
    assert at(dps, "infDPS.prest.CNPJ") == DECISAO
    assert at(dps, "infDPS.toma.CNPJ") == o.company_id
    assert at(dps, "infDPS.toma.email") == "fiscal@loja.com.br"
    assert at(dps, "infDPS.toma.end.endNac.cMun") == "3550308"
    assert at(dps, "infDPS.serv.cServ.cTribNac") == "010501"
    assert at(dps, "infDPS.valores.vServPrest.vServ") == 79.9
    api.post(f"/v1/platform/invoices/{first}/nfse", {}, op).problem(409, "fiscal_document_exists")
    poll(now() + timedelta(minutes=1))
    documents = api.get(f"/v1/platform/fiscal-documents?invoiceId={first}", op).expect(200)
    assert len(documents) == 1
    assert documents[0]["status"] == "authorized"
    assert documents[0]["number"] == "101"

    # The company sees it on the invoice and downloads it; another company does not
    inv = api.get(f"/v1/billing/invoices/{first}", o).expect(200)
    assert inv["nfse"]["status"] == "authorized"
    assert inv["nfse"]["number"] == "101"
    assert api.get(f"/v1/billing/invoices/{first}/nfse/pdf", o).expect(200)["fileName"] == "nfse-101.pdf"
    other = api.signup("Loja Outra")
    api.get(f"/v1/billing/invoices/{first}/nfse/pdf", other).problem(404, "not_found")

    # The next invoice: its NFS-e is pending once it is paid, the job sends it
    cycle(api, o.company_id, end + timedelta(hours=1))
    following = instant(api.get("/v1/billing/subscription", o).expect(200)["periodEnd"])
    cycle(api, o.company_id, following - timedelta(days=5) + timedelta(hours=1))
    second = api.get("/v1/billing/invoices", o).expect(200)[0]["id"]
    assert second != first
    assert api.post(f"/v1/platform/invoices/{second}/mark-paid", {"note": "Boleto"}, op).expect(200)["status"] == "paid"
    assert api.get(f"/v1/billing/invoices/{second}", o).expect(200)["nfse"]["status"] == "pending"
    sent = len(fake.sent)
    for after in (timedelta(minutes=1), timedelta(minutes=2)):
        poll(now() + after)
    assert len(fake.sent) == sent + 1
    assert api.get(f"/v1/billing/invoices/{second}", o).expect(200)["nfse"]["status"] == "authorized"

    # A refunded invoice: the operator cancels its NFS-e and may issue it again
    cancel = f"/v1/platform/fiscal-documents/{documents[0]['id']}/cancel"
    api.post(cancel, {"reason": "curto"}, op).invalid("reason")
    api.post(cancel, {"reason": "Pode recusar o cancelamento"}, op).problem(422, "fiscal_rejected")
    assert api.post(cancel, {"reason": "Fatura estornada ao cliente"}, op).expect(200)["status"] == "cancelling"
    refreshed = api.post(f"/v1/platform/fiscal-documents/{documents[0]['id']}/refresh", {}, op).expect(200)
    assert refreshed["status"] == "cancelled"
    assert api.post(f"/v1/platform/invoices/{first}/nfse", {}, op).expect(202)["status"] == "pending"
    assert len(api.get(f"/v1/platform/fiscal-documents?companyId={o.company_id}", op).expect(200)) == 3
    # The certificate removed: nothing more is issued
    api.send("DELETE", "/v1/platform/fiscal/certificate", token=op.access).expect(204)
    assert api.get("/v1/platform/fiscal/settings", op).expect(200)["missing"] == ["certificate"]
