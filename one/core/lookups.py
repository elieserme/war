"""
/v1/utils (docs/04 §13): lookups of public data in external services, cached (CEP 30 days, CNPJ
7 days, cities and banks 30 days; failures are not cached). With EXTERNAL_LOOKUPS_ENABLED=false
nothing is called and every lookup answers 503. The CEP and the CNPJ are public (the signup uses
them); the cities and the banks need a session.
"""

from __future__ import annotations

import json
import logging
import urllib.error
import urllib.request
from decimal import Decimal

from django.conf import settings
from django.core.cache import cache
from django.urls import path

from core import access, problems
from core.http import ok, origin_of
from core.resources import View
from core.service_codes import urlpatterns as service_codes
from core.text import is_valid_cnpj, is_valid_state, is_valid_zip, normalize_cnpj, only_digits

log = logging.getLogger("decisao")
DAY = 24 * 3600


class NotFound(Exception):
    """A 404 of the service"""


def fetch(url: str) -> tuple[int, bytes]:
    """The HTTP GET (the tests put the services in its place)"""
    request = urllib.request.Request(url, headers={"Accept": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=5) as response:  # noqa: S310 (the URLs of the settings)
            return response.status, response.read(4 << 20)
    except urllib.error.HTTPError as error:
        return error.code, b""


def get(url: str):
    status, body = fetch(url)
    if status == 404:
        raise NotFound
    if not 200 <= status <= 299:
        raise OSError(f"{url} answered {status}")
    return json.loads(body, parse_float=Decimal)


def require_enabled() -> None:
    if not settings.EXTERNAL_LOOKUPS_ENABLED:
        raise problems.Problem(
            503,
            "lookups_disabled",
            "Consulta indisponível",
            "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).",
        )


def fail(error: Exception, not_found: str) -> problems.Problem:
    if isinstance(error, NotFound):
        return problems.not_found(not_found)
    log.warning("External lookup failed: %s", error)
    return problems.Problem(
        503,
        "lookup_unavailable",
        "Consulta indisponível",
        "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.",
    )


def text(value) -> str | None:
    """A JSON string or number as text"""
    if isinstance(value, str):
        return value
    if isinstance(value, (int, Decimal)) and not isinstance(value, bool):
        return str(value)
    return None


def blank(value) -> str | None:
    value = text(value)
    return value.strip() or None if value is not None else None


def digits(value) -> str | None:
    value = text(value)
    return only_digits(value) or None if value is not None else None


def base(url: str) -> str:
    return url.rstrip("/")


def lookup_cep(code: str) -> dict:
    """BrasilAPI first; ViaCEP when BrasilAPI fails for another reason than an unknown CEP"""
    key = "lookup:cep:" + code
    found = cache.get(key)
    if found is not None:
        return found
    require_enabled()
    try:
        b = get(f"{base(settings.BRASILAPI_URL)}/cep/v2/{code}")
        ibge = b.get("ibge") if isinstance(b.get("ibge"), dict) else {}
        address = {
            "zipCode": digits(b.get("cep")),
            "street": blank(b.get("street")),
            "district": blank(b.get("neighborhood")),
            "city": blank(b.get("city")),
            "cityIbgeCode": blank(ibge.get("city")),
            "state": text(b.get("state")),
        }
    except NotFound:
        raise problems.not_found("CEP não encontrado.") from None
    except (OSError, ValueError) as error:
        log.warning("BrasilAPI failed for the CEP %s, trying ViaCEP: %s", code, error)
        try:
            v = get(f"{base(settings.VIACEP_URL)}/ws/{code}/json/")
        except (NotFound, OSError, ValueError) as again:
            raise fail(again, "CEP não encontrado.") from None
        if v.get("erro") is not None:
            raise problems.not_found("CEP não encontrado.") from None
        only = {k: v[k] if isinstance(v.get(k), str) else None for k in ("cep", "logradouro", "bairro", "localidade")}
        address = {
            "zipCode": digits(only["cep"]),
            "street": blank(only["logradouro"]),
            "district": blank(only["bairro"]),
            "city": blank(only["localidade"]),
            "cityIbgeCode": blank(v.get("ibge") if isinstance(v.get("ibge"), str) else None),
            "state": v.get("uf") if isinstance(v.get("uf"), str) else None,
        }
    cache.set(key, address, 30 * DAY)
    return address


def lookup_cnpj(number: str) -> dict:
    key = "lookup:cnpj:" + number
    found = cache.get(key)
    if found is not None:
        return found
    require_enabled()
    try:
        c = get(f"{base(settings.BRASILAPI_URL)}/cnpj/v1/{number}")
    except (NotFound, OSError, ValueError) as error:
        raise fail(error, "CNPJ não encontrado.") from None
    street, kind = text(c.get("logradouro")), text(c.get("descricao_tipo_de_logradouro"))
    if kind is not None and street is not None and not street.upper().startswith(kind.upper()):
        street = kind + " " + street
    cnae = None
    if isinstance(c.get("cnae_fiscal"), int) and not isinstance(c.get("cnae_fiscal"), bool):
        cnae = {"code": f"{c['cnae_fiscal']:07d}", "description": blank(c.get("cnae_fiscal_descricao"))}
    data = {
        "cnpj": text(c.get("cnpj")),
        "legalName": blank(c.get("razao_social")),
        "tradeName": blank(c.get("nome_fantasia")),
        "status": blank(c.get("descricao_situacao_cadastral")),
        "openedAt": text(c.get("data_inicio_atividade")),
        "cnae": cnae,
        "email": blank(c.get("email")),
        "phone": digits(c.get("ddd_telefone_1")),
        "address": {
            "zipCode": digits(c.get("cep")),
            "street": blank(street),
            "number": blank(c.get("numero")),
            "complement": blank(c.get("complemento")),
            "district": blank(c.get("bairro")),
            "city": blank(c.get("municipio")),
            "cityIbgeCode": text(c.get("codigo_municipio_ibge")),
            "state": text(c.get("uf")),
        },
    }
    cache.set(key, data, 7 * DAY)
    return data


def cities(state: str) -> list:
    key = "lookup:cities:" + state
    found = cache.get(key)
    if found is not None:
        return found
    require_enabled()
    try:
        rows = get(f"{base(settings.IBGE_URL)}/api/v1/localidades/estados/{state}/municipios")
    except (NotFound, OSError, ValueError) as error:
        raise fail(error, "UF não encontrada.") from None
    rows = [r for r in rows if isinstance(r, dict)]
    # Without a name first, then by name
    rows.sort(key=lambda r: (isinstance(r.get("nome"), str), r.get("nome") if isinstance(r.get("nome"), str) else ""))
    result = [{"ibgeCode": text(r.get("id")), "name": r.get("nome")} for r in rows]
    cache.set(key, result, 30 * DAY)
    return result


def banks() -> list:
    """Only the banks with a COMPE code, by code"""
    key = "lookup:banks"
    found = cache.get(key)
    if found is not None:
        return found
    require_enabled()
    try:
        rows = get(f"{base(settings.BRASILAPI_URL)}/banks/v1")
    except (NotFound, OSError, ValueError) as error:
        raise fail(error, "Lista de bancos indisponível.") from None
    coded = []
    for b in rows:
        code = b.get("code") if isinstance(b, dict) else None
        if isinstance(code, int) and not isinstance(code, bool):
            coded.append(
                {"code": f"{code:03d}", "name": b.get("name"), "fullName": b.get("fullName"), "ispb": b.get("ispb")}
            )
    coded.sort(key=lambda b: b["code"])
    cache.set(key, coded, 30 * DAY)
    return coded


class Cep(View):
    def get(self, request, cep):
        number = only_digits(cep)
        if not number or not is_valid_zip(number):
            raise problems.invalid("cep", "CEP deve ter 8 dígitos.")
        return ok(lookup_cep(number))


class Cnpj(View):
    def get(self, request, cnpj):
        number = normalize_cnpj(cnpj)
        if not is_valid_cnpj(number):
            raise problems.invalid("cnpj", "CNPJ inválido.")
        return ok(lookup_cnpj(number))


class Cities(View):
    def get(self, request):
        access.authenticate(request)
        state = (origin_of(request).param("state") or "").strip().upper()
        if not is_valid_state(state):
            raise problems.invalid("state", "UF inválida.")
        return ok(cities(state))


class Banks(View):
    def get(self, request):
        access.authenticate(request)
        return ok(banks())


urlpatterns = [
    path("v1/utils/cep/<str:cep>", Cep.as_view()),
    path("v1/utils/cnpj/<str:cnpj>", Cnpj.as_view()),
    path("v1/utils/ibge/cities", Cities.as_view()),
    path("v1/utils/banks", Banks.as_view()),
    *service_codes,
]
