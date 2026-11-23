"""
The fiscal settings of a company and its certificate A1 (docs/11 §3), the contract of the Go API
(api/internal/fiscal): fiscal.read sees them, fiscal.manage changes them and sends the certificate.
The company and its configuration go to the ACBr API with every change (when it has the e-mail and
the address the ACBr API requires); a change of the registration of the company marks them to be
sent again (acbr_synced_at null). The certificate and its password go to the ACBr API and are not
kept: only its holder, CNPJ and validity are.
"""

from __future__ import annotations

import contextlib
import json
import math
import re
from datetime import UTC, datetime, timedelta, timezone
from decimal import Decimal, InvalidOperation
from pathlib import Path

from django.conf import settings
from django.db import transaction
from django.urls import path

from accounts.models import Company, Membership
from core import access, images, mail, problems, service_codes
from core.audit import now
from core.http import body_of, no_content, ok, required
from core.json import instant
from core.openapi import SCHEMAS
from core.resources import View
from core.sealer import seal, unseal
from core.spec import Errors
from fiscal import acbr
from fiscal.models import FiscalSettings

# The schemas of the Go API's document (api/internal/docs/custom.json), the same contract
SCHEMAS.update(json.loads((Path(__file__).parent / "schemas.json").read_text(encoding="utf-8")))

HOMOLOGATION, PRODUCTION = "homologacao", "producao"
MAX_CERTIFICATE = 64 << 10
BRT = timezone(timedelta(hours=-3))
DIGITS = re.compile(r"\D")
# The CNPJ may have letters (the alphanumeric CNPJ, from July 2026)
NOT_CNPJ = re.compile(r"[^0-9A-Z]")
CFOP_INTERNAL = re.compile(r"^5\d{3}$")
CFOP_INTERSTATE = re.compile(r"^6\d{3}$")
NATIONAL_CODE = re.compile(r"^\d{6}$")
IBGE = re.compile(r"^\d{7}$")


def crt(regime: str) -> int:
    """The código de regime tributário of the NF-e"""
    return {"simples_nacional": 1, "simples_excesso": 2, "mei": 4}.get(regime, 3)


def reg_trib(regime: str, special: int) -> dict:
    """Optante do Simples (ME/EPP 3, MEI 2) or not (1); the sublimite exceeded pays the ISS apart"""
    if regime == "mei":
        return {"opSimpNac": 2, "regEspTrib": special}
    if regime in ("simples_nacional", "simples_excesso"):
        return {"opSimpNac": 3, "regApTribSN": 2 if regime == "simples_excesso" else 1, "regEspTrib": special}
    return {"opSimpNac": 1, "regEspTrib": special}


def load(tenant: str, lock: bool = False) -> FiscalSettings:
    """The settings of the company (the defaults, unsaved, when it has none)"""
    query = FiscalSettings.objects.filter(tenant_id=tenant)
    if lock:
        query = query.select_for_update()
    return query.first() or FiscalSettings(tenant_id=tenant)


def ensure(tenant: str, actor) -> None:
    """The row of the company with the defaults, for the writes that set one part"""
    moment = now()
    FiscalSettings.objects.get_or_create(
        tenant_id=tenant,
        defaults={"created_at": moment, "created_by": actor, "updated_at": moment, "updated_by": actor},
    )


def company_of(tenant: str) -> Company:
    company = Company.objects.filter(id=tenant).first()
    if company is None:
        raise problems.not_found()
    return company


def empresa(c: Company) -> dict:
    """The company as the ACBr API keeps it"""
    out = {
        "cpf_cnpj": c.id,
        "nome_razao_social": c.legal_name,
        "email": c.email or "",
        "endereco": {
            "logradouro": c.street or "",
            "numero": c.number or "",
            "bairro": c.district or "",
            "codigo_municipio": c.city_ibge_code or "",
            "uf": c.state or "",
            "codigo_pais": "1058",
            "pais": "Brasil",
            "cep": DIGITS.sub("", c.zip_code or ""),
        },
    }
    for key, value in (
        ("inscricao_estadual", c.state_registration),
        ("inscricao_municipal", c.municipal_registration),
        ("nome_fantasia", c.trade_name),
        ("fone", DIGITS.sub("", c.phone or "")),
    ):
        if value:
            out[key] = value
    if c.complement:
        out["endereco"]["complemento"] = c.complement
    if c.city:
        out["endereco"]["cidade"] = c.city
    return out


def incomplete(c: Company) -> list[str]:
    """What the ACBr API requires of the company and it lacks"""
    out = []
    if not c.email:
        out.append("email")
    if not all((c.street, c.number, c.district, c.zip_code, c.city_ibge_code, c.state)):
        out.append("address")
    return out


def missing(c: Company, s: FiscalSettings, moment: datetime) -> list[str]:
    """What the company lacks to issue, in the order the screen shows it"""
    out = incomplete(c)
    if s.nfe_enabled:
        if not c.state_registration:
            out.append("stateRegistration")
        if crt(c.tax_regime) == 3:
            out.append("taxRegime")
    if s.nfse_enabled:
        if not c.municipal_registration:
            out.append("municipalRegistration")
        if not s.nfse_national_code:
            out.append("nationalCode")
        if s.acbr_synced_at is not None and s.nfse_provider is None:
            out.append("city")
        if s.nfse_city_credentials and s.nfse_prefecture_sealed is None:
            out.append("prefectureCredentials")
    if s.certificate_valid_until is None:
        out.append("certificate")
    elif moment >= s.certificate_valid_until:
        out.append("certificateExpired")
    return out


def days_left(until: datetime, moment: datetime) -> int:
    # rounded up, as the warnings count them: 20 days less a second is still 20
    return math.ceil((until - moment).total_seconds() / 86400)


def optional_instant(value):
    return instant(value) if value else None


def view(c: Company, s: FiscalSettings) -> dict:
    moment = now()
    certificate = None
    if s.certificate_valid_until is not None:
        certificate = {
            "subject": s.certificate_subject,
            "cnpj": s.certificate_cnpj,
            "issuer": s.certificate_issuer,
            "serialNumber": s.certificate_serial,
            "thumbprint": s.certificate_thumbprint,
            "validFrom": optional_instant(s.certificate_valid_from),
            "validUntil": instant(s.certificate_valid_until),
            "daysLeft": days_left(s.certificate_valid_until, moment),
            "expired": moment >= s.certificate_valid_until,
            "uploadedAt": optional_instant(s.certificate_uploaded_at),
        }
    return {
        "available": acbr.client() is not None,
        "nfe": {
            "enabled": s.nfe_enabled,
            "environment": s.nfe_environment,
            "series": s.nfe_series,
            "nextNumberHomologacao": s.nfe_next_number_homologacao,
            "nextNumberProducao": s.nfe_next_number_producao,
            "operationNature": s.nfe_operation_nature,
            "cfopInternal": s.nfe_cfop_internal,
            "cfopInterstate": s.nfe_cfop_interstate,
            "additionalInfo": s.nfe_additional_info,
            "crt": crt(c.tax_regime),
        },
        "nfse": {
            "enabled": s.nfse_enabled,
            "environment": s.nfse_environment,
            "nationalCode": s.nfse_national_code,
            "municipalCode": s.nfse_municipal_code,
            "issRate": f"{s.nfse_iss_rate:.2f}" if s.nfse_iss_rate is not None else None,
            "specialRegime": s.nfse_special_regime,
            "provider": s.nfse_provider,
            "cityEnvironments": list(s.nfse_city_environments or []),
            "cityCredentials": list(s.nfse_city_credentials or []),
            "prefectureCredentialsSet": s.nfse_prefecture_sealed is not None,
        },
        "certificate": certificate,
        "syncedAt": optional_instant(s.acbr_synced_at),
        "missing": missing(c, s, moment),
    }


def answer(tenant: str):
    return ok(view(company_of(tenant), load(tenant)))


class CompanyIncomplete(Exception):
    """A company the ACBr API does not take yet (no e-mail or address): its settings are kept"""


def incomplete_problem(c: Company) -> problems.Problem:
    labels = {"email": "o e-mail", "address": "o endereço completo, com o código IBGE da cidade"}
    parts = [labels[m] for m in incomplete(c)]
    return problems.Problem(
        422,
        "fiscal_company_incomplete",
        "Cadastro da empresa incompleto",
        "Complete no cadastro da empresa " + " e ".join(parts) + ".",
    )


def sync(client: acbr.Acbr, tenant: str, actor) -> None:
    """Sends the company and its configuration: the empresa, the NF-e (CRT, environment), the city
    of the NFS-e and its configuration. CompanyIncomplete when the company lacks what the ACBr API
    requires."""
    c = company_of(tenant)
    if incomplete(c):
        raise CompanyIncomplete
    s = load(tenant)
    try:
        client.save_empresa(empresa(c))
        client.configure_nfe(tenant, {"CRT": crt(c.tax_regime), "ambiente": s.nfe_environment})
        provider, environments, credentials = None, [], []
        try:
            city = client.city(c.city_ibge_code)
        except acbr.CityNotServed:
            city = None
        if city is not None:
            provider, environments, credentials = city.provider, city.environments, city.credentials
            config = {
                "regTrib": reg_trib(c.tax_regime, s.nfse_special_regime),
                "numeracao_automatica": True,
                "ambiente": s.nfse_environment,
            }
            if s.nfse_prefecture_sealed:
                config["prefeitura"] = json.loads(unseal(s.nfse_prefecture_sealed))
            client.configure_nfse(tenant, config)
    except acbr.AcbrError as error:
        raise acbr.problem(error) from None
    except (OSError, RuntimeError) as error:
        raise acbr.problem(error) from None
    with transaction.atomic():
        ensure(tenant, actor)
        FiscalSettings.objects.filter(tenant_id=tenant).update(
            acbr_synced_at=now(),
            nfse_provider=provider,
            nfse_city_environments=environments,
            nfse_city_credentials=credentials,
        )


def synced(client: acbr.Acbr, tenant: str, actor) -> None:
    """Makes sure the ACBr API has the company before a certificate or a credential"""
    if load(tenant).acbr_synced_at is not None:
        return
    try:
        sync(client, tenant, actor)
    except CompanyIncomplete:
        raise incomplete_problem(company_of(tenant)) from None


def available() -> acbr.Acbr:
    client = acbr.client()
    if client is None:
        raise acbr.unavailable()
    return client


# ---- PUT /v1/fiscal/settings


def blank(value) -> str | None:
    if value is None:
        return None
    text = value.strip()
    return text or None


def section(body: dict, name: str) -> dict | None:
    value = body.get(name)
    if value is None:
        return None
    if not isinstance(value, dict):
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser um objeto.")
    return value


def typed(body: dict, name: str, kind, described: str, prefix: str):
    value = body.get(name)
    if value is None:
        return None
    if isinstance(value, bool) and kind is not bool or not isinstance(value, kind):
        raise problems.bad_request(f"JSON inválido: o valor de '{prefix}{name}' deve ser {described}.")
    return value


def apply(s: FiscalSettings, body: dict, e: Errors) -> None:
    """Merges the request into the settings (a field left out keeps its value)"""

    def environment(path: str, value, attr: str):
        if value is None:
            return
        if value not in (HOMOLOGATION, PRODUCTION):
            e.add(path, "Use homologacao ou producao.")
            return
        setattr(s, attr, value)

    def number(path: str, value, low: int, high: int, attr: str):
        if value is None:
            return
        if not low <= value <= high:
            e.add(path, f"deve estar entre {low} e {high}")
            return
        setattr(s, attr, value)

    n = section(body, "nfe")
    if n is not None:
        p = "nfe."
        enabled = typed(n, "enabled", bool, "true ou false", p)
        if enabled is not None:
            s.nfe_enabled = enabled
        environment("nfe.environment", typed(n, "environment", str, "um texto", p), "nfe_environment")
        number("nfe.series", typed(n, "series", int, "um número inteiro", p), 0, 889, "nfe_series")
        number(
            "nfe.nextNumberHomologacao",
            typed(n, "nextNumberHomologacao", int, "um número inteiro", p),
            1,
            999_999_999,
            "nfe_next_number_homologacao",
        )
        number(
            "nfe.nextNumberProducao",
            typed(n, "nextNumberProducao", int, "um número inteiro", p),
            1,
            999_999_999,
            "nfe_next_number_producao",
        )
        nature = typed(n, "operationNature", str, "um texto", p)
        if nature is not None:
            nature = nature.strip()
            if not nature or len(nature) > 60:
                e.add("nfe.operationNature", "Informe a natureza da operação (até 60 caracteres).")
            else:
                s.nfe_operation_nature = nature
        internal = typed(n, "cfopInternal", str, "um texto", p)
        if internal is not None:
            if CFOP_INTERNAL.match(internal):
                s.nfe_cfop_internal = internal
            else:
                e.add("nfe.cfopInternal", "O CFOP de dentro do estado tem 4 dígitos e começa com 5.")
        interstate = typed(n, "cfopInterstate", str, "um texto", p)
        if interstate is not None:
            if CFOP_INTERSTATE.match(interstate):
                s.nfe_cfop_interstate = interstate
            else:
                e.add("nfe.cfopInterstate", "O CFOP interestadual tem 4 dígitos e começa com 6.")
        info = typed(n, "additionalInfo", str, "um texto", p)
        if info is not None:
            s.nfe_additional_info = blank(info)
            if s.nfe_additional_info and len(s.nfe_additional_info) > 2000:
                e.add("nfe.additionalInfo", "Até 2000 caracteres.")
    n = section(body, "nfse")
    if n is not None:
        p = "nfse."
        enabled = typed(n, "enabled", bool, "true ou false", p)
        if enabled is not None:
            s.nfse_enabled = enabled
        environment("nfse.environment", typed(n, "environment", str, "um texto", p), "nfse_environment")
        code = typed(n, "nationalCode", str, "um texto", p)
        if code is not None:
            code = blank(code)
            s.nfse_national_code = DIGITS.sub("", code) if code else None
            if s.nfse_national_code is not None and not NATIONAL_CODE.match(s.nfse_national_code):
                e.add("nfse.nationalCode", "O código de tributação nacional tem 6 dígitos.")
            elif s.nfse_national_code is not None and service_codes.find(s.nfse_national_code) is None:
                e.add("nfse.nationalCode", "Código fora da lista de serviços nacional da NFS-e.")
        municipal = typed(n, "municipalCode", str, "um texto", p)
        if municipal is not None:
            s.nfse_municipal_code = blank(municipal)
            if s.nfse_municipal_code and len(s.nfse_municipal_code) > 20:
                e.add("nfse.municipalCode", "Até 20 caracteres.")
        rate = typed(n, "issRate", (int, Decimal, str), "um número", p)
        if rate is not None:
            try:
                value = Decimal(str(rate))
            except InvalidOperation:
                raise problems.bad_request("JSON inválido: o valor de 'nfse.issRate' deve ser um número.") from None
            if value < 0 or value > 5 or value.as_tuple().exponent < -2:
                e.add("nfse.issRate", "A alíquota do ISS vai de 0 a 5%, com até 2 casas.")
            else:
                s.nfse_iss_rate = value
        regime = typed(n, "specialRegime", int, "um número inteiro", p)
        number("nfse.specialRegime", regime, 0, 6, "nfse_special_regime")


class Settings(View):
    def get(self, request):
        _, tenant = access.start(request, "fiscal.read")
        return answer(tenant)

    def put(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        confirm = typed(body, "confirmProduction", bool, "true ou false", "") or False
        tenant = caller.allow("fiscal.manage")
        client = available()
        with transaction.atomic():
            s = load(tenant, lock=True)
            before = (s.nfe_environment, s.nfse_environment)
            e = Errors()
            apply(s, body, e)
            e.check()
            # Production: the documents have fiscal value, so the change is confirmed
            to_production = (s.nfe_environment == PRODUCTION and before[0] != PRODUCTION) or (
                s.nfse_environment == PRODUCTION and before[1] != PRODUCTION
            )
            if to_production and not confirm:
                raise problems.invalid(
                    "confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal."
                )
            moment = now()
            if s.created_at is None:
                s.created_at, s.created_by = moment, caller.user_id
            s.updated_at, s.updated_by = moment, caller.user_id
            s.save()
        # Without the e-mail or the address of the company the settings are kept, not sent
        with contextlib.suppress(CompanyIncomplete):
            sync(client, tenant, caller.user_id)
        return answer(tenant)


# ---- the certificate


def clear_certificate(tenant: str, actor) -> None:
    FiscalSettings.objects.filter(tenant_id=tenant).update(
        certificate_subject=None,
        certificate_cnpj=None,
        certificate_issuer=None,
        certificate_serial=None,
        certificate_thumbprint=None,
        certificate_valid_from=None,
        certificate_valid_until=None,
        certificate_uploaded_at=None,
        certificate_uploaded_by=None,
        certificate_warned_days=None,
        updated_at=now(),
        updated_by=actor,
    )


def moment_of(text) -> datetime | None:
    if not text:
        return None
    value = datetime.fromisoformat(str(text).replace("Z", "+00:00"))
    return value if value.tzinfo else value.replace(tzinfo=UTC)


class Certificate(View):
    def put(self, request):
        """multipart with file (the A1, .pfx or .p12) and password: both go to the ACBr API and are
        not kept; the certificate must be of the company (the root of its CNPJ) and valid"""
        caller = access.authenticate(request)
        try:
            data, fields = images.upload_parts(request)
        except problems.Problem as error:
            if error.errors and "file" in error.errors:
                raise problems.invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.") from None
            raise
        tenant = caller.allow("fiscal.manage")
        e = Errors()
        # A PKCS #12 is a DER SEQUENCE
        if not data or len(data) > MAX_CERTIFICATE or data[0] != 0x30:
            e.add("file", "Envie o certificado A1 (.pfx ou .p12, até 64 KB).")
        password = fields.get("password") or ""
        if not password:
            e.add("password", "Informe a senha do certificado.")
        elif len(password) > 255:
            e.add("password", "Até 255 caracteres.")
        e.check()
        client = available()
        synced(client, tenant, caller.user_id)
        try:
            answer_ = client.put_certificate(tenant, data, password)
        except acbr.AcbrError as error:
            if 400 <= error.status < 500 and error.status not in (402, 429):
                raise problems.Problem(
                    422,
                    "certificate_invalid",
                    "Certificado recusado",
                    f"A ACBr API recusou o certificado: confira o arquivo e a senha. ({error.message})",
                ) from None
            raise acbr.problem(error) from None
        except (OSError, RuntimeError) as error:
            raise acbr.problem(error) from None
        moment = now()
        cnpj = NOT_CNPJ.sub("", str(answer_.get("cpf_cnpj") or "").upper())
        until = moment_of(answer_.get("not_valid_after"))
        refused = ""
        if len(cnpj) != 14 or cnpj[:8] != tenant[:8]:
            refused = f"O certificado é de outro CPF/CNPJ ({cnpj}). Envie o certificado A1 de {tenant}."
        elif until is None or moment >= until:
            day = until.astimezone(BRT).strftime("%d/%m/%Y") if until else "?"
            refused = f"O certificado venceu em {day}. Envie um certificado válido."
        if refused:
            # It is not of use: out of the ACBr API too, so no note goes with it
            try:
                client.delete_certificate(tenant)
            except (acbr.AcbrError, OSError, RuntimeError) as error:
                raise acbr.problem(error) from None
            clear_certificate(tenant, caller.user_id)
            raise problems.invalid("file", refused)
        with transaction.atomic():
            ensure(tenant, caller.user_id)
            FiscalSettings.objects.filter(tenant_id=tenant).update(
                certificate_subject=str(answer_.get("subject_name") or "")[:500],
                certificate_cnpj=cnpj,
                certificate_issuer=str(answer_.get("issuer_name") or "")[:500],
                certificate_serial=str(answer_.get("serial_number") or "")[:100],
                certificate_thumbprint=str(answer_.get("thumbprint") or "")[:100],
                certificate_valid_from=moment_of(answer_.get("not_valid_before")),
                certificate_valid_until=until,
                certificate_uploaded_at=moment,
                certificate_uploaded_by=caller.user_id,
                certificate_warned_days=None,
                updated_at=moment,
                updated_by=caller.user_id,
            )
        return answer(tenant)

    def delete(self, request):
        caller, tenant = access.start(request, "fiscal.manage")
        client = available()
        try:
            client.delete_certificate(tenant)
        except (acbr.AcbrError, OSError, RuntimeError) as error:
            raise acbr.problem(error) from None
        clear_certificate(tenant, caller.user_id)
        return no_content()


# ---- the prefecture and the cities


class Prefecture(View):
    def put(self, request):
        """The login of the prefecture of the cities that ask one, sealed (the configuration of the
        NFS-e at the ACBr API is replaced whole, so it goes with every change) and never answered
        back. All blank removes it."""
        caller = access.authenticate(request)
        body = required(body_of(request))
        login = blank(typed(body, "login", str, "um texto", ""))
        secret = typed(body, "password", str, "um texto", "") or ""
        token = blank(typed(body, "token", str, "um texto", ""))
        tenant = caller.allow("fiscal.manage")
        e = Errors()
        for name, value in (("login", login), ("password", secret), ("token", token)):
            if value and len(value) > 255:
                e.add(name, "Até 255 caracteres.")
        e.check()
        client = available()
        credentials = {k: v for k, v in (("login", login), ("senha", secret), ("token", token)) if v}
        sealed = seal(json.dumps(credentials)) if credentials else None
        with transaction.atomic():
            ensure(tenant, caller.user_id)
            FiscalSettings.objects.filter(tenant_id=tenant).update(
                nfse_prefecture_sealed=sealed, acbr_synced_at=None, updated_at=now(), updated_by=caller.user_id
            )
        synced(client, tenant, caller.user_id)
        return answer(tenant)


class Cities(View):
    def get(self, request, ibge: str):
        """How the ACBr API issues the NFS-e of the municipality: its provider, environments and
        the credentials the prefecture asks"""
        access.start(request, "fiscal.read")
        if not IBGE.match(ibge):
            raise problems.invalid("ibge", "O código IBGE do município tem 7 dígitos.")
        client = available()
        try:
            city = client.city(ibge)
        except acbr.CityNotServed:
            raise problems.not_found("A ACBr API não emite NFS-e neste município.") from None
        except (acbr.AcbrError, OSError, RuntimeError) as error:
            raise acbr.problem(error) from None
        return ok(
            {
                "ibgeCode": city.ibge_code,
                "state": city.state,
                "name": city.name,
                "provider": city.provider,
                "environments": city.environments,
                "credentials": city.credentials,
            }
        )


Settings.openapi_request = "FiscalSettingsInput"
Settings.openapi_response = "FiscalSettings"
Certificate.openapi_form = "FiscalCertificateForm"
Certificate.openapi_response = "FiscalSettings"
Prefecture.openapi_request = "FiscalPrefectureInput"
Prefecture.openapi_response = "FiscalSettings"
Cities.openapi_response = "FiscalCity"


# ---- the expiry of the certificates

# The days before the expiry when the owners are told; 0 is once it expired
WARNINGS = (30, 7, 1)


def run(moment: datetime | None = None) -> int:
    """The job of the certificates (hourly): an e-mail to the owners 30, 7 and 1 day before the
    expiry and once it expired. The e-mails enqueued."""
    from accounts import catalog

    moment = moment or now()
    rows = (
        FiscalSettings.objects.filter(
            certificate_valid_until__isnull=False, certificate_valid_until__lt=moment + timedelta(days=31)
        )
        .exclude(certificate_warned_days=0)
        .select_related("tenant")
        .order_by("tenant_id")
    )
    sent = 0
    for s in rows:
        if s.tenant.status != "active":
            continue
        until = s.certificate_valid_until
        left = math.ceil((until - moment).total_seconds() / 86400)
        level = -1
        if moment >= until:
            level = 0
        else:
            for w in WARNINGS:
                if left <= w:
                    level = w
        if level < 0 or (s.certificate_warned_days is not None and s.certificate_warned_days <= level):
            continue
        with transaction.atomic():
            FiscalSettings.objects.filter(tenant_id=s.tenant_id).update(certificate_warned_days=level)
            owners = (
                Membership.objects.filter(
                    tenant_id=s.tenant_id, status="active", roles__code=catalog.OWNER, user__blocked_at__isnull=True
                )
                .select_related("user")
                .order_by("user__email")
                .distinct()
            )
            template = "certificate_expired" if level == 0 else "certificate_expiring"
            for m in owners:
                mail.enqueue(
                    m.user.email,
                    template,
                    {
                        "name": m.user.name,
                        "company": s.tenant.trade_name,
                        "days": str(max(left, 0)),
                        "validUntil": until.astimezone(BRT).strftime("%d/%m/%Y"),
                        "link": settings.WEB_URL + "/settings/fiscal",
                    },
                )
                sent += 1
    return sent


urlpatterns = [
    path("v1/fiscal/settings", Settings.as_view()),
    path("v1/fiscal/certificate", Certificate.as_view()),
    path("v1/fiscal/prefecture-credentials", Prefecture.as_view()),
    path("v1/fiscal/cities/<str:ibge>", Cities.as_view()),
]
