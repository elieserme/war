"""
The client of the ACBr API (docs/11 §2), as the Go API's fiscal/acbr.go: the account of
decisao.net, where every company is an empresa with its certificate. The OAuth token lasts 30 days
and its endpoint takes 4 requests an hour, so it is kept in AcbrToken (sealed), shared by the
workers, and asked again only a day before its end or after a 401. A 429 waits for its Retry-After
(up to 5 s) once. transport is the HTTP call (the tests put a fake ACBr API in its place). The
certificate, its password and the credentials of the prefecture are never logged.
"""

from __future__ import annotations

import base64
import json
import logging
import re
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
from datetime import datetime, timedelta

from django.conf import settings
from django.db import IntegrityError, transaction

from core import problems
from core.audit import now
from core.sealer import seal, unseal

log = logging.getLogger("decisao")

SCOPE = "empresa nfe nfse"
CITY_TTL = timedelta(days=1)
_CNPJ_LIKE = re.compile(r"^[0-9A-Z]{14}$|^[0-9]{11}$")


def transport(method: str, url: str, headers: dict, body: bytes | None) -> tuple[int, dict, bytes]:
    request = urllib.request.Request(url, data=body, method=method, headers=headers)
    try:
        with urllib.request.urlopen(request, timeout=30) as response:  # noqa: S310 (the URL of the settings)
            return response.status, dict(response.headers), response.read(8 << 20)
    except urllib.error.HTTPError as error:
        return error.code, dict(error.headers or {}), error.read(1 << 20)


def unavailable() -> problems.Problem:
    return problems.Problem(
        503,
        "fiscal_unavailable",
        "Emissão fiscal indisponível",
        "A emissão de notas fiscais não está disponível no momento. Fale com o suporte.",
    )


class AcbrError(Exception):
    """An answer of the ACBr API other than 2xx"""

    def __init__(self, status: int, code: str, message: str):
        super().__init__(f"ACBr API {status} {code}: {message}")
        self.status, self.code, self.message = status, code, message


def is_not_found(error: Exception) -> bool:
    return isinstance(error, AcbrError) and error.status == 404


def problem(error: Exception) -> problems.Problem:
    """The error as the clients read it: what it refused (4xx) is 422 with its message; no credits
    is 503; the rest is 502"""
    if isinstance(error, problems.Problem):
        return error
    if isinstance(error, AcbrError):
        if error.status == 402:
            log.error("ACBr API: no credits code=%s message=%s", error.code, error.message)
            return problems.Problem(
                503,
                "fiscal_credits_exhausted",
                "Emissão fiscal indisponível",
                "A emissão de notas está suspensa no momento. Fale com o suporte.",
            )
        if 400 <= error.status < 500 and error.status not in (401, 429):
            return problems.Problem(422, "fiscal_rejected", "Recusado pela ACBr API", error.message)
        log.warning("ACBr API status=%s code=%s message=%s", error.status, error.code, error.message)
        return problems.Problem(
            502,
            "fiscal_provider_error",
            "Falha na ACBr API",
            "O serviço de emissão não respondeu como esperado. Tente de novo em instantes.",
        )
    log.warning("ACBr API: %s", error)
    return problems.Problem(
        502,
        "fiscal_provider_error",
        "Falha na ACBr API",
        "O serviço de emissão não respondeu. Tente de novo em instantes.",
    )


def error_of(status: int, raw: bytes) -> AcbrError:
    """{"error": {"code", "message", "errors": [{"message"}]}}, or a message at the top"""
    code, message = "", ""
    try:
        body = json.loads(raw or b"{}")
    except ValueError:
        body = None
    if isinstance(body, dict):
        error = body.get("error")
        if isinstance(error, dict):
            code = str(error.get("code") or "")
            parts = [str(error.get("message") or "").strip()]
            parts += [str(x.get("message") or "").strip() for x in error.get("errors") or [] if isinstance(x, dict)]
            message = " ".join(p for p in parts if p)
        if not message:
            message = f"{body.get('message') or ''} {body.get('detail') or ''}".strip()
    if not message:
        message = raw.decode(errors="replace").strip()[:300]
    return AcbrError(status, code, message or f"HTTP {status}")


def redact(path: str) -> str:
    """The path without the CNPJ of the company, for the log"""
    return "/".join("{cpf_cnpj}" if _CNPJ_LIKE.match(p) else p for p in path.split("/"))


@dataclass
class City:
    ibge_code: str
    state: str
    name: str
    provider: str
    environments: list[str] = field(default_factory=list)
    credentials: list[str] = field(default_factory=list)


class CityNotServed(Exception):
    """A municipality without NFS-e at the ACBr API"""


_memory: dict[str, tuple[str, datetime]] = {}
_cities: dict[str, tuple[City | None, datetime]] = {}
_lock = threading.Lock()


def client() -> Acbr | None:
    """The client of the settings, or None when the emission is off (no credentials)"""
    if not settings.ACBR_CLIENT_ID or not settings.ACBR_CLIENT_SECRET:
        return None
    return Acbr()


class Acbr:
    def __init__(self):
        self.base = settings.ACBR_BASE_URL.rstrip("/")
        self.auth = settings.ACBR_AUTH_URL
        self.id, self.secret = settings.ACBR_CLIENT_ID, settings.ACBR_CLIENT_SECRET

    # ---- the token

    def bearer(self, stale: str = "") -> str:
        """The token in memory, the one of AcbrToken, or a new one (the row held, so the workers ask
        once). stale is a token the API refused, never used again."""
        from fiscal.models import AcbrToken

        def fresh(token: str, expires: datetime) -> bool:
            return bool(token) and token != stale and expires - now() > timedelta(days=1)

        with _lock:
            cached = _memory.get(self.id)
            if cached and fresh(*cached):
                return cached[0]
            for _attempt in range(2):
                try:
                    with transaction.atomic():
                        row = AcbrToken.objects.select_for_update().filter(id=1).first()
                        if row is not None:
                            try:
                                token = unseal(row.access_token)
                            except ValueError:  # another key: ask a new one
                                token = ""
                            if fresh(token, row.expires_at):
                                _memory[self.id] = (token, row.expires_at)
                                return token
                        token, expires = self.new_token()
                        sealed = seal(token)
                        if row is None:
                            AcbrToken.objects.create(id=1, access_token=sealed, expires_at=expires, updated_at=now())
                        else:
                            AcbrToken.objects.filter(id=1).update(
                                access_token=sealed, expires_at=expires, updated_at=now()
                            )
                        _memory[self.id] = (token, expires)
                        return token
                except IntegrityError:
                    continue  # another worker made the row first: read it
            raise AcbrError(500, "token", "the token could not be kept")

    def new_token(self) -> tuple[str, datetime]:
        body = urllib.parse.urlencode(
            {"grant_type": "client_credentials", "client_id": self.id, "client_secret": self.secret, "scope": SCOPE}
        ).encode()
        headers = {"Content-Type": "application/x-www-form-urlencoded", "Accept": "application/json"}
        status, _, raw = transport("POST", self.auth, headers, body)
        if status != 200:
            raise RuntimeError(f"ACBr token: {status} {raw.decode(errors='replace').strip()[:300]}")
        data = json.loads(raw or b"{}")
        token = data.get("access_token")
        if not token:
            raise RuntimeError("ACBr token: no access_token in the answer")
        seconds = int(data.get("expires_in") or 30 * 24 * 3600)
        return token, now() + timedelta(seconds=seconds)

    # ---- the requests

    def do(self, method: str, path: str, body=None, raw: bool = False):
        """The JSON of the answer (raw: its bytes, a PDF or an XML)"""
        payload = json.dumps(body).encode() if body is not None else None
        stale = ""
        for attempt in range(2):
            token = self.bearer(stale)
            headers = {"Authorization": "Bearer " + token, "Accept": "*/*" if raw else "application/json"}
            if payload is not None:
                headers["Content-Type"] = "application/json"
            status, answer_headers, answer = transport(method, self.base + path, headers, payload)
            if status == 401 and attempt == 0:
                stale = token
                continue
            if status == 429 and attempt == 0:
                try:
                    wait = int(answer_headers.get("Retry-After") or 1)
                except ValueError:
                    wait = 1
                time.sleep(min(max(wait, 1), 5))
                continue
            if status >= 300:
                error = error_of(status, answer)
                log.info(
                    "ACBr API method=%s path=%s status=%s code=%s request=%s",
                    method,
                    redact(path),
                    status,
                    error.code,
                    answer_headers.get("x-request-id", ""),
                )
                raise error
            if raw:
                return answer
            return json.loads(answer) if answer.strip() else None
        raise AcbrError(401, "Unauthorized", "token refused")

    # ---- the empresa of a company and its configuration

    def save_empresa(self, empresa: dict) -> None:
        """PUT replaces it; POST creates it when it is not there yet"""
        try:
            self.do("PUT", "/empresas/" + empresa["cpf_cnpj"], empresa)
        except AcbrError as error:
            if not is_not_found(error):
                raise
            self.do("POST", "/empresas", empresa)

    def configure_nfe(self, cnpj: str, config: dict) -> None:
        self.do("PUT", f"/empresas/{cnpj}/nfe", config)

    def configure_nfse(self, cnpj: str, config: dict) -> None:
        self.do("PUT", f"/empresas/{cnpj}/nfse", config)

    def put_certificate(self, cnpj: str, pfx: bytes, password: str) -> dict:
        """Sends the A1 (.pfx) and its password; neither is kept here"""
        body = {"certificado": base64.b64encode(pfx).decode(), "password": password}
        return self.do("PUT", f"/empresas/{cnpj}/certificado", body) or {}

    def delete_certificate(self, cnpj: str) -> None:
        try:
            self.do("DELETE", f"/empresas/{cnpj}/certificado")
        except AcbrError as error:
            if not is_not_found(error):
                raise

    def city(self, ibge: str) -> City:
        """The municipality of the IBGE code, kept a day"""
        cached = _cities.get(ibge)
        if cached and now() - cached[1] < CITY_TTL:
            if cached[0] is None:
                raise CityNotServed(ibge)
            return cached[0]
        try:
            data = self.do("GET", "/nfse/cidades/" + urllib.parse.quote(ibge)) or {}
        except AcbrError as error:
            if is_not_found(error):
                _cities[ibge] = (None, now())
                raise CityNotServed(ibge) from None
            raise
        city = City(
            ibge_code=str(data.get("codigo_ibge") or ibge),
            state=str(data.get("uf") or ""),
            name=str(data.get("municipio") or ""),
            provider=str(data.get("provedor") or ""),
            environments=list(data.get("ambientes") or []),
            credentials=list(data.get("credenciais") or []),
        )
        _cities[ibge] = (city, now())
        return city

    # ---- the NFS-e (docs/11 §6)

    def issue_nfse(self, dps: dict) -> dict:
        return self.do("POST", "/nfse/dps", dps) or {}

    def nfse(self, acbr_id: str) -> dict:
        return self.do("GET", "/nfse/" + urllib.parse.quote(acbr_id)) or {}

    def cancel_nfse(self, acbr_id: str, code: str, reason: str) -> dict:
        body = {"motivo": reason}
        if code:
            body["codigo"] = code
        return self.do("POST", f"/nfse/{urllib.parse.quote(acbr_id)}/cancelamento", body) or {}

    def nfse_cancellation(self, acbr_id: str) -> dict:
        return self.do("GET", f"/nfse/{urllib.parse.quote(acbr_id)}/cancelamento") or {}

    def file(self, kind: str, acbr_id: str, what: str) -> bytes:
        """The PDF (DANFE, DANFSe) or the XML of an authorized nota; kind is nfe or nfse"""
        return self.do("GET", f"/{kind}/{urllib.parse.quote(acbr_id)}/{what}", raw=True)

    def email(self, kind: str, acbr_id: str, emails: list[str]) -> None:
        """Sends the nota by e-mail (no address: the one of the customer)"""
        body = {"destinatarios": [{"email": e} for e in emails]}
        self.do("POST", f"/{kind}/{urllib.parse.quote(acbr_id)}/email", body)

    # ---- the NF-e (docs/11 §5)

    def issue_nfe(self, body: dict) -> dict:
        return self.do("POST", "/nfe", body) or {}

    def nfe(self, acbr_id: str) -> dict:
        return self.do("GET", "/nfe/" + urllib.parse.quote(acbr_id)) or {}

    def cancel_nfe(self, acbr_id: str, reason: str) -> dict:
        """Asks the SEFAZ the cancellation, with the justificativa (15 to 255 characters)"""
        return self.do("POST", f"/nfe/{urllib.parse.quote(acbr_id)}/cancelamento", {"justificativa": reason}) or {}

    def nfe_cancellation(self, acbr_id: str) -> dict:
        return self.do("GET", f"/nfe/{urllib.parse.quote(acbr_id)}/cancelamento") or {}

    # ---- the events of the NF-e (docs/11 §11.4)

    def correct_nfe(self, acbr_id: str, text: str) -> dict:
        """Asks a carta de correção of an authorized NF-e"""
        return self.do("POST", f"/nfe/{urllib.parse.quote(acbr_id)}/carta-correcao", {"correcao": text}) or {}

    def nfe_event(self, acbr_id: str) -> dict:
        """An event of an NF-e (a CC-e) as the ACBr API has it now"""
        return self.do("GET", "/nfe/eventos/" + urllib.parse.quote(acbr_id)) or {}

    def inutilize(self, body: dict) -> dict:
        """Asks the inutilização of numbers of NF-e"""
        return self.do("POST", "/nfe/inutilizacoes", body) or {}

    def inutilization(self, acbr_id: str) -> dict:
        return self.do("GET", "/nfe/inutilizacoes/" + urllib.parse.quote(acbr_id)) or {}

    def event_file(self, base: str, acbr_id: str, what: str) -> bytes:
        """The PDF or the XML of an event; base is /nfe/eventos/ or /nfe/inutilizacoes/"""
        return self.do("GET", f"{base}{urllib.parse.quote(acbr_id)}/{what}", raw=True)


def event_messages(event: dict | None) -> list[dict] | None:
    """What the SEFAZ said in an event (the authorization of an NF-e or its cancellation): the
    status and its reason, and the message to the issuer"""
    if not event:
        return None
    said = []
    if event.get("motivo_status"):
        said.append({"codigo": str(event.get("codigo_status", 0)), "descricao": event["motivo_status"]})
    if event.get("mensagem"):
        said.append({"codigo": str(event.get("codigo_mensagem", 0)), "descricao": event["mensagem"]})
    return said or None


def forget() -> None:
    """Clears the token and the cities in memory (the tests)"""
    _memory.clear()
    _cities.clear()
