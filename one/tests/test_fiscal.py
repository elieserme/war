"""
The fiscal settings and the certificate A1 (docs/11 §3), ported from the Go API's fiscal_test.go.
The ACBr API is a fake in place of the HTTP transport: the password of the certificate picks the
answer ("senha" a valid one of the company, "outro" of another CNPJ, "vencido" expired, anything
else refused).
"""

from __future__ import annotations

import base64
import json
import threading
import urllib.parse
from datetime import UTC, datetime, timedelta

import pytest

from fiscal import acbr, views
from fiscal.models import AcbrToken, FiscalSettings
from tests.conftest import file_form, json_of, mails

CLIENT, SECRET = "decisao-e2e", "segredo-e2e"
BASE, AUTH = "https://acbr.test", "https://auth.acbr.test/token"
PFX = bytes([0x30, 0x82, 0x0A, 0x01, 0x02, 0x03])


def iso(at: datetime) -> str:
    return at.astimezone(UTC).strftime("%Y-%m-%dT%H:%M:%SZ")


class FakeAcbr:
    def __init__(self):
        self.lock = threading.Lock()
        self.tokens = 0
        self.revoked = ""
        self.empresas: dict[str, dict] = {}
        self.nfe: dict[str, dict] = {}
        self.nfse: dict[str, dict] = {}
        self.certs: set[str] = set()
        # The NFS-e (test_fiscal_documents.py): processando until asked (then autorizada), unless stuck
        self.notas: dict[str, dict] = {}
        self.sent: list[dict] = []
        self.emails = 0
        self.stuck = False
        # The NF-e (test_fiscal_nfe.py): pendente until asked (then autorizado)
        self.nfes: dict[str, dict] = {}

    def __call__(self, method: str, url: str, headers: dict, body: bytes | None):
        with self.lock:
            return self.answer(method, url, headers, body)

    def answer(self, method, url, headers, body):
        if url == AUTH:
            form = dict(urllib.parse.parse_qsl((body or b"").decode()))
            if (
                form.get("client_id") != CLIENT
                or form.get("client_secret") != SECRET
                or form.get("grant_type") != "client_credentials"
                or "nfse" not in form.get("scope", "")
            ):
                return 401, {}, b'{"error": "invalid_client"}'
            self.tokens += 1
            return 200, {}, json.dumps({"access_token": f"tok-{self.tokens}", "expires_in": 2592000}).encode()
        token = headers.get("Authorization", "").removeprefix("Bearer ")
        if not token.startswith("tok-") or token == self.revoked:
            return 401, {}, b'{"error": {"code": "Unauthorized", "message": "Token inv\xc3\xa1lido"}}'
        path = url.removeprefix(BASE)
        data = json.loads(body) if body else {}
        parts = path.strip("/").split("/")
        not_found = 404, {}, b'{"error": {"code": "NotFound", "message": "N\xc3\xa3o encontrado"}}'
        if parts[0] == "empresas" and len(parts) == 1 and method == "POST":
            self.empresas[data["cpf_cnpj"]] = data
            return 200, {}, b"{}"
        if parts[0] == "empresas" and len(parts) == 2 and method == "PUT":
            if parts[1] not in self.empresas:
                return not_found
            self.empresas[parts[1]] = data
            return 200, {}, b"{}"
        if parts[0] == "empresas" and len(parts) == 3 and parts[2] in ("nfe", "nfse"):
            getattr(self, parts[2])[parts[1]] = data
            return 200, {}, b"{}"
        if parts[0] == "empresas" and len(parts) == 3 and parts[2] == "certificado":
            cnpj = parts[1]
            if method == "DELETE":
                if cnpj not in self.certs:
                    return not_found
                self.certs.discard(cnpj)
                return 204, {}, b""
            if cnpj not in self.empresas:
                return not_found
            pfx = base64.b64decode(data["certificado"])
            if not pfx or pfx[0] != 0x30:
                return 400, {}, b'{"error": {"code": "InvalidCertificate", "message": "Arquivo inv\xc3\xa1lido"}}'
            holder, until = cnpj, datetime.now(UTC) + timedelta(days=365)
            if data["password"] == "outro":
                holder = "11222333000181"
            elif data["password"] == "vencido":
                until = datetime.now(UTC) - timedelta(days=2)
            elif data["password"] != "senha":
                return 400, {}, b'{"error": {"code": "InvalidCertificatePassword", "message": "Senha inv\xc3\xa1lida"}}'
            self.certs.add(cnpj)
            answer = {
                "id": "c1",
                "serial_number": "5A3F",
                "issuer_name": "AC SOLUTI Multipla v5",
                "not_valid_before": iso(datetime.now(UTC) - timedelta(days=10)),
                "not_valid_after": iso(until),
                "thumbprint": "AB12CD34",
                "subject_name": f"CN=LOJA A LTDA:{holder}",
                "cpf_cnpj": holder,
                "nome_razao_social": "LOJA A LTDA",
            }
            return 200, {}, json.dumps(answer).encode()
        if parts[:2] == ["nfse", "cidades"]:
            cities = {
                "3550308": {
                    "codigo_ibge": "3550308",
                    "uf": "SP",
                    "municipio": "São Paulo",
                    "provedor": "padrao",
                    "ambientes": ["homologacao", "producao"],
                    "credenciais": [],
                },
                "4106902": {
                    "codigo_ibge": "4106902",
                    "uf": "PR",
                    "municipio": "Curitiba",
                    "provedor": "ISSCuritiba",
                    "ambientes": ["producao"],
                    "credenciais": ["login", "senha"],
                },
            }
            city = cities.get(parts[2])
            return (200, {}, json.dumps(city).encode()) if city else not_found
        if parts[0] == "nfse":
            return self.nfse_answer(method, parts, data) or not_found
        if parts[0] == "nfe":
            return self.nfe_answer(method, parts, data) or not_found
        return not_found

    def nfe_of(self, n: dict) -> bytes:
        body = {"id": n["id"], "status": n["status"], "referencia": n["referencia"], "modelo": 55}
        body |= {"serie": n["serie"], "numero": n["numero"]}
        if n["status"] in ("autorizado", "cancelado"):
            body |= {
                "chave": "35261112345678000195550010000000011000000017",
                "data_emissao": "2026-11-22T10:00:00-03:00",
                "autorizacao": {
                    "status": "registrado",
                    "codigo_status": 100,
                    "motivo_status": "Autorizado o uso da NF-e",
                },
            }
        elif n["status"] == "rejeitado":
            body["autorizacao"] = {
                "status": "rejeitado",
                "codigo_status": 778,
                "motivo_status": "Rejeição: Informado NCM inexistente",
            }
        return json.dumps(body).encode()

    def nfe_answer(self, method, parts, data):
        events = self.event_answer(method, parts, data)
        if events is not None:
            return events
        if parts == ["nfe"] and method == "POST":
            self.sent.append(data)
            for n in self.nfes.values():
                if n["referencia"] == data.get("referencia"):
                    return 200, {}, self.nfe_of(n)
            ide = data["infNFe"]["ide"]
            n = {"id": f"nfe-{len(self.nfes) + 1}", "referencia": data.get("referencia"), "status": "pendente"}
            n |= {"serie": ide["serie"], "numero": ide["nNF"]}
            if any(item["prod"]["NCM"] == "99999999" for item in data["infNFe"]["det"]):
                n["status"] = "rejeitado"
            self.nfes[n["id"]] = n
            return 200, {}, self.nfe_of(n)
        n = self.nfes.get(parts[1]) if len(parts) > 1 else None
        if n is None:
            return None
        if len(parts) == 2 and method == "GET":
            if n["status"] == "pendente":
                n["status"] = "autorizado"
            return 200, {}, self.nfe_of(n)
        what = parts[2]
        if what == "cancelamento" and method == "POST":
            if "recusar" in data["justificativa"]:
                reason = "Rejeição: prazo de cancelamento superior ao previsto"
                refused = {"id": "e1", "status": "rejeitado", "codigo_status": 501, "motivo_status": reason}
                return 200, {}, json.dumps(refused).encode()
            return 200, {}, b'{"id": "e1", "status": "pendente"}'
        if what == "cancelamento":
            n["status"] = "cancelado"
            reason = "Evento registrado e vinculado a NF-e"
            return (
                200,
                {},
                json.dumps(
                    {"id": "e1", "status": "registrado", "codigo_status": 135, "motivo_status": reason}
                ).encode(),
            )
        if what == "pdf":
            return 200, {"Content-Type": "application/pdf"}, b"%PDF-1.4 danfe"
        if what == "xml":
            return 200, {"Content-Type": "application/xml"}, b"<nfeProc/>"
        return None

    def event_answer(self, method, parts, data):
        """The CC-e and the inutilizações (docs/11 §11.4): pendente when sent, registrado when asked; a
        text with recusar is rejected by the SEFAZ"""
        sent = (method == "POST" and len(parts) == 3 and parts[2] == "carta-correcao") or (
            method == "POST" and parts == ["nfe", "inutilizacoes"]
        )
        if sent:
            self.sent.append(data)
            prefix, text = (
                ("cce-", data.get("correcao", ""))
                if parts[-1] == "carta-correcao"
                else ("inut-", data.get("justificativa", ""))
            )
            answer = {"id": f"{prefix}{len(self.sent)}", "status": "pendente"}
            if "recusar" in text:
                answer |= {
                    "status": "rejeitado",
                    "codigo_status": 573,
                    "motivo_status": "Rejeição: Duplicidade de evento",
                }
            return 200, {}, json.dumps(answer).encode()
        if len(parts) < 3 or parts[1] not in ("eventos", "inutilizacoes") or method != "GET":
            return None
        if len(parts) == 3:
            answer = {"id": parts[2], "status": "registrado", "codigo_status": 135}
            answer |= {"motivo_status": "Evento registrado e vinculado a NF-e", "numero_protocolo": "135260000000001"}
            return 200, {}, json.dumps(answer).encode()
        if parts[3] == "pdf":
            return 200, {"Content-Type": "application/pdf"}, b"%PDF-1.4 evento"
        return 200, {"Content-Type": "application/xml"}, b"<procEventoNFe/>"

    def nota(self, n: dict) -> bytes:
        body = {"id": n["id"], "status": n["status"], "referencia": n["referencia"], "mensagens": []}
        if n["status"] in ("autorizada", "cancelada"):
            body |= {
                "numero": "101",
                "codigo_verificacao": "ABC123",
                "link_url": "https://nfse.example/101",
                "data_emissao": "2026-11-22T10:00:00-03:00",
                "DPS": {"serie": "1", "nDPS": "7"},
            }
        return json.dumps(body).encode()

    def nfse_answer(self, method, parts, data):
        if parts == ["nfse", "dps"] and method == "POST":
            self.sent.append(data)
            for n in self.notas.values():
                if n["referencia"] == data.get("referencia"):
                    return 200, {}, self.nota(n)
            if data["infDPS"]["serv"]["cServ"]["cTribNac"] == "990101":
                message = "Código de tributação nacional inexistente"
                return 400, {}, json.dumps({"error": {"code": "ValidationFailed", "message": message}}).encode()
            n = {"id": f"nfse-{len(self.notas) + 1}", "referencia": data.get("referencia"), "status": "processando"}
            self.notas[n["id"]] = n
            return 200, {}, self.nota(n)
        n = self.notas.get(parts[1]) if len(parts) > 1 else None
        if n is None:
            return None
        if len(parts) == 2 and method == "GET":
            if n["status"] == "processando" and not self.stuck:
                n["status"] = "autorizada"
            return 200, {}, self.nota(n)
        what = parts[2]
        if what == "cancelamento" and method == "POST":
            if "recusar" in data["motivo"]:
                refused = {
                    "id": "c1",
                    "status": "rejeitado",
                    "mensagens": [{"codigo": "E1", "descricao": "Prazo expirado"}],
                }
                return 200, {}, json.dumps(refused).encode()
            return 200, {}, b'{"id": "c1", "status": "pendente", "mensagens": []}'
        if what == "cancelamento":
            n["status"] = "cancelada"
            return 200, {}, b'{"id": "c1", "status": "concluido", "mensagens": []}'
        if what == "pdf":
            return 200, {"Content-Type": "application/pdf"}, b"%PDF-1.4 danfse"
        if what == "xml":
            return 200, {"Content-Type": "application/xml"}, b"<NFSe/>"
        if what == "email":
            self.emails += 1
            return 200, {}, b'{"id": "e1", "status": "pending"}'
        return None


@pytest.fixture
def fake(settings, monkeypatch) -> FakeAcbr:
    f = FakeAcbr()
    settings.ACBR_CLIENT_ID, settings.ACBR_CLIENT_SECRET = CLIENT, SECRET
    settings.ACBR_BASE_URL, settings.ACBR_AUTH_URL = BASE, AUTH
    monkeypatch.setattr(acbr, "transport", f)
    acbr.forget()
    yield f
    acbr.forget()


def fiscal_company(api, o, city: str, ibge: str, state: str) -> None:
    api.put(
        "/v1/companies/current",
        {
            "legalName": "Loja A Ltda",
            "tradeName": "Loja A",
            "taxRegime": "simples_nacional",
            "stateRegistration": "110042490114",
            "municipalRegistration": "12345",
            "email": "fiscal@loja.com.br",
            "phone": "(11) 99999-0000",
            "zipCode": "01001000",
            "street": "Praça da Sé",
            "number": "1",
            "district": "Sé",
            "city": city,
            "cityIbgeCode": ibge,
            "state": state,
        },
        o,
    ).expect(200)


def upload(api, o, password: str, data: bytes = PFX):
    body, kind = file_form(data, "a1.pfx", "application/x-pkcs12", "password", password)
    return api.send("PUT", "/v1/fiscal/certificate", data=body, content_type=kind, token=o.access)


def test_the_fiscal_settings_go_to_the_acbr_api(api, fake):
    o = api.signup("Loja A")
    cnpj = o.company_id
    settings = api.get("/v1/fiscal/settings", o).expect(200)
    assert settings["available"] is True
    assert settings["nfe"]["environment"] == "homologacao"
    assert settings["nfe"]["nextNumberHomologacao"] == 1
    assert settings["nfe"]["crt"] == 1
    assert settings["certificate"] is None
    assert settings["syncedAt"] is None
    assert settings["missing"] == ["email", "address", "certificate"]
    # Without the e-mail and the address the settings are kept and not sent
    kept = api.put("/v1/fiscal/settings", {"nfse": {"enabled": True, "nationalCode": "01.07.01", "issRate": "2.5"}}, o)
    kept = kept.expect(200)
    assert kept["nfse"]["nationalCode"] == "010701"
    assert kept["nfse"]["issRate"] == "2.50"
    assert kept["syncedAt"] is None
    assert cnpj not in fake.empresas
    upload(api, o, "senha").problem(422, "fiscal_company_incomplete")
    # With the registration: the empresa, the NF-e (CRT 1) and the NFS-e of São Paulo (opSimpNac 3)
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    synced = api.put("/v1/fiscal/settings", {"nfe": {"enabled": True, "series": 2, "cfopInternal": "5405"}}, o)
    synced = synced.expect(200)
    assert synced["syncedAt"] is not None
    assert synced["nfse"]["provider"] == "padrao"
    assert synced["nfe"]["cfopInternal"] == "5405"
    assert synced["nfe"]["series"] == 2
    assert synced["missing"] == ["certificate"]
    empresa = fake.empresas[cnpj]
    assert empresa["inscricao_municipal"] == "12345"
    assert empresa["fone"] == "11999990000"
    assert empresa["endereco"]["codigo_municipio"] == "3550308"
    assert fake.nfe[cnpj] == {"CRT": 1, "ambiente": "homologacao"}
    assert fake.nfse[cnpj]["regTrib"] == {"opSimpNac": 3, "regApTribSN": 1, "regEspTrib": 0}
    # A change of the company is sent again with the next fiscal write
    assert api.get("/v1/companies/current", o).expect(200)["municipalRegistration"] == "12345"
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    assert api.get("/v1/fiscal/settings", o).expect(200)["syncedAt"] is None
    # Production is confirmed
    api.put("/v1/fiscal/settings", {"nfe": {"environment": "producao"}}, o).invalid("confirmProduction")
    production = api.put("/v1/fiscal/settings", {"nfe": {"environment": "producao"}, "confirmProduction": True}, o)
    assert production.expect(200)["nfe"]["environment"] == "producao"
    assert fake.nfe[cnpj]["ambiente"] == "producao"
    for field, body in {
        "nfe.environment": {"nfe": {"environment": "teste"}},
        "nfe.cfopInternal": {"nfe": {"cfopInternal": "6102"}},
        "nfe.series": {"nfe": {"series": 900}},
        "nfse.nationalCode": {"nfse": {"nationalCode": "123"}},
        "nfse.issRate": {"nfse": {"issRate": 7}},
    }.items():
        api.put("/v1/fiscal/settings", body, o).invalid(field)
    # One token for all of it: the endpoint takes 4 an hour
    assert fake.tokens == 1


def test_the_certificate_is_sent_to_the_acbr_api_and_only_its_data_kept(api, fake):
    o = api.signup("Loja A")
    cnpj = o.company_id
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    upload(api, o, "").invalid("password")
    upload(api, o, "senha", b"texto").invalid("file")
    upload(api, o, "errada").problem(422, "certificate_invalid")
    # Of another CNPJ, or expired: refused and taken out of the ACBr API
    upload(api, o, "outro").invalid("file")
    assert cnpj not in fake.certs
    upload(api, o, "vencido").invalid("file")
    assert api.get("/v1/fiscal/settings", o).expect(200)["certificate"] is None
    sent = upload(api, o, "senha").expect(200)
    assert sent["certificate"]["cnpj"] == cnpj
    assert sent["certificate"]["issuer"] == "AC SOLUTI Multipla v5"
    assert sent["certificate"]["expired"] is False
    assert sent["certificate"]["daysLeft"] >= 364
    assert sent["missing"] == []
    assert FiscalSettings.objects.filter(tenant_id=cnpj, certificate_thumbprint="AB12CD34").count() == 1
    assert "senha" not in json_of(api.get("/v1/fiscal/settings", o).expect(200))
    manager = api.member(o, "manager")
    assert api.get("/v1/fiscal/settings", manager).expect(200)["certificate"]["cnpj"] == cnpj
    upload(api, manager, "senha").problem(403, "forbidden")
    api.get("/v1/fiscal/settings", api.member(o, "seller")).problem(403, "forbidden")
    api.delete("/v1/fiscal/certificate", manager).problem(403, "forbidden")
    api.delete("/v1/fiscal/certificate", o).expect(204)
    assert cnpj not in fake.certs
    assert api.get("/v1/fiscal/settings", o).expect(200)["missing"] == ["certificate"]


def test_the_prefecture_credentials_are_sealed_and_sent_with_the_nfse_configuration(api, fake):
    o = api.signup("Loja A")
    cnpj = o.company_id
    fiscal_company(api, o, "Curitiba", "4106902", "PR")
    city = api.get("/v1/fiscal/cities/4106902", o).expect(200)
    assert city["provider"] == "ISSCuritiba"
    assert city["credentials"] == ["login", "senha"]
    api.get("/v1/fiscal/cities/9999999", o).problem(404, "not_found")
    api.get("/v1/fiscal/cities/123", o).invalid("ibge")
    settings = api.put("/v1/fiscal/settings", {"nfse": {"enabled": True, "nationalCode": "140101"}}, o).expect(200)
    assert settings["nfse"]["cityCredentials"] == ["login", "senha"]
    assert settings["missing"] == ["prefectureCredentials", "certificate"]
    saved = api.put("/v1/fiscal/prefecture-credentials", {"login": "loja", "password": "s3cr3t"}, o).expect(200)
    assert saved["nfse"]["prefectureCredentialsSet"] is True
    assert "s3cr3t" not in json_of(api.get("/v1/fiscal/settings", o).expect(200))
    assert fake.nfse[cnpj]["prefeitura"] == {"login": "loja", "senha": "s3cr3t"}
    sealed = FiscalSettings.objects.get(tenant_id=cnpj).nfse_prefecture_sealed
    assert "s3cr3t" not in sealed and "loja" not in sealed
    # A later change of the NFS-e sends them again (the configuration is replaced whole)
    api.put("/v1/fiscal/settings", {"nfse": {"environment": "producao"}, "confirmProduction": True}, o).expect(200)
    assert fake.nfse[cnpj]["prefeitura"] == {"login": "loja", "senha": "s3cr3t"}
    assert fake.nfse[cnpj]["ambiente"] == "producao"
    cleared = api.put("/v1/fiscal/prefecture-credentials", {}, o).expect(200)
    assert cleared["nfse"]["prefectureCredentialsSet"] is False
    assert "prefeitura" not in fake.nfse[cnpj]


def test_a_revoked_acbr_token_is_asked_again(api, fake):
    o = api.signup("Loja A")
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    api.put("/v1/fiscal/settings", {}, o).expect(200)
    assert fake.tokens == 1
    fake.revoked = "tok-1"
    api.put("/v1/fiscal/settings", {}, o).expect(200)
    assert fake.tokens == 2
    # The token is shared: sealed in AcbrToken, not in clear
    assert not AcbrToken.objects.get(id=1).access_token.startswith("tok-")


def test_without_the_acbr_account_the_emission_is_off(api, settings):
    settings.ACBR_CLIENT_ID = settings.ACBR_CLIENT_SECRET = ""
    o = api.signup("Loja A")
    assert api.get("/v1/fiscal/settings", o).expect(200)["available"] is False
    api.put("/v1/fiscal/settings", {}, o).problem(503, "fiscal_unavailable")
    upload(api, o, "senha").problem(503, "fiscal_unavailable")
    api.delete("/v1/fiscal/certificate", o).problem(503, "fiscal_unavailable")
    api.put("/v1/fiscal/prefecture-credentials", {"login": "x"}, o).problem(503, "fiscal_unavailable")
    api.get("/v1/fiscal/cities/3550308", o).problem(503, "fiscal_unavailable")


def test_the_owners_are_warned_before_the_certificate_expires(api, fake):
    o = api.signup("Loja A")
    fiscal_company(api, o, "São Paulo", "3550308", "SP")
    upload(api, o, "senha").expect(200)
    until = FiscalSettings.objects.get(tenant_id=o.company_id).certificate_valid_until

    def run(at: datetime) -> None:
        with api.capture(execute=True):
            views.run(at)

    run(until - timedelta(days=40))
    assert mails(o.email, "certificate_expiring") == 0
    run(until - timedelta(days=29))
    run(until - timedelta(days=28))
    assert mails(o.email, "certificate_expiring") == 1
    # The job did not run at 7 days: the one at 1 day stands for it
    run(until - timedelta(hours=12))
    assert mails(o.email, "certificate_expiring") == 2
    run(until + timedelta(hours=1))
    run(until + timedelta(hours=48))
    assert mails(o.email, "certificate_expired") == 1
    assert mails(o.email, "certificate_expiring") == 2
    # A new certificate starts the warnings again
    upload(api, o, "senha").expect(200)
    assert api.get("/v1/fiscal/settings", o).expect(200)["missing"] == []
