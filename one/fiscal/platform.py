"""
The NFS-e of the subscriptions (docs/11 §8), the contract of the Go API (api/internal/fiscal/platform.go):
decisao.net issues it to the company when an invoice is paid. Its issuer is one row of
platform_fiscal_settings (one more empresa of the same ACBr account), kept by the operators in
Admin › Fiscal with its certificate; the documents are in platform_fiscal_document and follow the job
of the documents of the companies.
"""

from __future__ import annotations

import contextlib
from datetime import datetime, timedelta
from decimal import Decimal

from django.db import IntegrityError, transaction
from django.db.models import Q
from django.urls import path

from billing.models import Invoice
from core import access, images, problems
from core.audit import now
from core.http import body_of, json_response, no_content, ok, origin_of, page_response, paging, required, uuid_param
from core.ids import new_id, path_id
from core.resources import View
from core.spec import Errors
from core.text import STATES, is_valid_cnpj, normalize_cnpj, utf16_len
from fiscal import acbr
from fiscal.documents import (
    AUTHORIZED,
    CANCELLED,
    CANCELLING,
    FAILED,
    PENDING,
    REJECTED,
    amount_of,
    cancel_document,
    cancel_reason,
    check,
    file_of,
    money,
    not_ready,
    platform_of,
    view,
)
from fiscal.models import TAX_REGIMES, PlatformFiscalDocument, PlatformFiscalSettings
from fiscal.views import (
    BRT,
    DIGITS,
    IBGE,
    MAX_CERTIFICATE,
    NOT_CNPJ,
    CompanyIncomplete,
    apply,
    available,
    blank,
    days_left,
    moment_of,
    optional_instant,
    reg_trib,
    section,
    typed,
)
from operators.auth import audit, operator

# The description of the service when the settings have none
DEFAULT_DESCRIPTION = "Licença de uso do software decisao.net (SaaS)"

# The codes of missing that stop the NFS-e of an invoice
PLATFORM_MISSING = {
    "cnpj": "o CNPJ",
    "legalName": "a razão social",
    "email": "o e-mail",
    "address": "o endereço completo",
    "municipalRegistration": "a inscrição municipal",
    "nationalCode": "o código de tributação nacional do serviço",
    "city": "uma cidade atendida pela emissão",
    "prefectureCredentials": "uma cidade que não peça as credenciais da prefeitura",
    "certificate": "o certificado digital",
    "certificateExpired": "um certificado digital dentro da validade",
}


def load_platform(lock: bool = False) -> PlatformFiscalSettings:
    """The issuer (the defaults, unsaved, when there is none)"""
    query = PlatformFiscalSettings.objects.filter(id=1)
    if lock:
        query = query.select_for_update()
    return query.first() or PlatformFiscalSettings(id=1)


def incomplete(p: PlatformFiscalSettings) -> list[str]:
    """What the ACBr API requires of the issuer and it lacks"""
    out = []
    if not p.cnpj:
        out.append("cnpj")
    if not p.legal_name:
        out.append("legalName")
    if not p.email:
        out.append("email")
    if not all((p.street, p.number, p.district, p.zip_code, p.city_ibge_code, p.state)):
        out.append("address")
    return out


def missing(p: PlatformFiscalSettings, moment: datetime) -> list[str]:
    """What the issuer lacks to issue, in the order the screen shows it"""
    out = incomplete(p)
    if not p.municipal_registration:
        out.append("municipalRegistration")
    if not p.nfse_national_code:
        out.append("nationalCode")
    if p.acbr_synced_at is not None and p.nfse_provider is None:
        out.append("city")
    # The credentials of a prefecture are not kept for the platform yet: a city that asks them
    # does not issue
    if p.nfse_city_credentials:
        out.append("prefectureCredentials")
    if p.certificate_valid_until is None:
        out.append("certificate")
    elif moment >= p.certificate_valid_until:
        out.append("certificateExpired")
    return out


def settings_view(p: PlatformFiscalSettings) -> dict:
    moment = now()
    certificate = None
    if p.certificate_valid_until is not None:
        certificate = {
            "subject": p.certificate_subject,
            "cnpj": p.certificate_cnpj,
            "issuer": p.certificate_issuer,
            "serialNumber": p.certificate_serial,
            "thumbprint": p.certificate_thumbprint,
            "validFrom": optional_instant(p.certificate_valid_from),
            "validUntil": optional_instant(p.certificate_valid_until),
            "daysLeft": days_left(p.certificate_valid_until, moment),
            "expired": moment >= p.certificate_valid_until,
            "uploadedAt": optional_instant(p.certificate_uploaded_at),
        }
    return {
        "available": acbr.client() is not None,
        "cnpj": p.cnpj,
        "legalName": p.legal_name,
        "tradeName": p.trade_name,
        "municipalRegistration": p.municipal_registration,
        "taxRegime": p.tax_regime,
        "email": p.email,
        "phone": p.phone,
        "address": {
            "zipCode": p.zip_code,
            "street": p.street,
            "number": p.number,
            "complement": p.complement,
            "district": p.district,
            "city": p.city,
            "cityIbgeCode": p.city_ibge_code,
            "state": p.state,
        },
        "nfse": {
            "enabled": p.nfse_enabled,
            "environment": p.nfse_environment,
            "nationalCode": p.nfse_national_code,
            "municipalCode": p.nfse_municipal_code,
            "issRate": f"{p.nfse_iss_rate:.2f}" if p.nfse_iss_rate is not None else None,
            "specialRegime": p.nfse_special_regime,
            "description": p.nfse_description or DEFAULT_DESCRIPTION,
            "provider": p.nfse_provider,
            "cityEnvironments": list(p.nfse_city_environments or []),
            "cityCredentials": list(p.nfse_city_credentials or []),
        },
        "certificate": certificate,
        "syncedAt": optional_instant(p.acbr_synced_at),
        "missing": missing(p, moment),
    }


def answer():
    return ok(settings_view(load_platform()))


def apply_platform(p: PlatformFiscalSettings, body: dict, e: Errors) -> None:
    """Merges the request into the settings (a field left out keeps its value)"""

    def text(name: str, size: int, attr: str, source: dict, prefix: str = "") -> None:
        if name not in source:
            return
        value = source.get(name)
        if value is not None and not isinstance(value, str):
            raise problems.bad_request(f"JSON inválido: o valor de '{prefix}{name}' deve ser um texto.")
        value = blank(value)
        setattr(p, attr, value)
        if value is not None and utf16_len(value) > size:
            e.add(prefix + name, f"Até {size} caracteres.")

    cnpj = typed(body, "cnpj", str, "um texto", "")
    if cnpj is not None:
        cnpj = normalize_cnpj(cnpj)
        if not is_valid_cnpj(cnpj):
            e.add("cnpj", "CNPJ inválido.")
        elif p.certificate_valid_until is not None and (p.cnpj or "") != cnpj:
            e.add("cnpj", "Remova o certificado digital antes de trocar o CNPJ.")
        else:
            p.cnpj = cnpj
    text("legalName", 255, "legal_name", body)
    text("tradeName", 255, "trade_name", body)
    text("municipalRegistration", 50, "municipal_registration", body)
    regime = typed(body, "taxRegime", str, "um texto", "")
    if regime is not None:
        if regime not in TAX_REGIMES:
            e.add("taxRegime", "Use " + ", ".join(TAX_REGIMES) + ".")
        else:
            p.tax_regime = regime
    text("email", 255, "email", body)
    if body.get("email") is not None and p.email and "@" not in p.email:
        e.add("email", "E-mail inválido.")
    text("phone", 30, "phone", body)
    a = section(body, "address")
    if a is not None:
        if "zipCode" in a:
            zip_code = blank(typed(a, "zipCode", str, "um texto", "address."))
            p.zip_code = DIGITS.sub("", zip_code) if zip_code else None
            if p.zip_code is not None and len(p.zip_code) != 8:
                e.add("address.zipCode", "O CEP tem 8 dígitos.")
        for name, attr in (
            ("street", "street"),
            ("number", "number"),
            ("complement", "complement"),
            ("district", "district"),
            ("city", "city"),
        ):
            text(name, 255, attr, a, "address.")
        if "cityIbgeCode" in a:
            p.city_ibge_code = blank(typed(a, "cityIbgeCode", str, "um texto", "address."))
            if p.city_ibge_code is not None and not IBGE.match(p.city_ibge_code):
                e.add("address.cityIbgeCode", "O código IBGE da cidade tem 7 dígitos.")
        if "state" in a:
            state = blank(typed(a, "state", str, "um texto", "address."))
            p.state = state.upper() if state else None
            if p.state is not None and p.state not in STATES:
                e.add("address.state", "UF inválida.")
    n = section(body, "nfse")
    if n is not None:
        # The NFS-e of the issuer has the fields of a company's
        apply(p, {"nfse": {k: v for k, v in n.items() if k != "description"}}, e)
        text("description", 500, "nfse_description", n, "nfse.")


def sync_platform(client: acbr.Acbr, actor) -> None:
    """Sends the issuer and its NFS-e configuration to the ACBr API"""
    p = load_platform()
    if incomplete(p):
        raise CompanyIncomplete
    empresa = {
        "cpf_cnpj": p.cnpj,
        "nome_razao_social": p.legal_name,
        "email": p.email,
        "endereco": {
            "logradouro": p.street or "",
            "numero": p.number or "",
            "bairro": p.district or "",
            "codigo_municipio": p.city_ibge_code or "",
            "uf": p.state or "",
            "codigo_pais": "1058",
            "pais": "Brasil",
            "cep": p.zip_code or "",
        },
    }
    for key, value in (
        ("inscricao_municipal", p.municipal_registration),
        ("nome_fantasia", p.trade_name),
        ("fone", DIGITS.sub("", p.phone or "")),
    ):
        if value:
            empresa[key] = value
    if p.complement:
        empresa["endereco"]["complemento"] = p.complement
    if p.city:
        empresa["endereco"]["cidade"] = p.city
    try:
        client.save_empresa(empresa)
        provider, environments, credentials = None, [], []
        try:
            city = client.city(p.city_ibge_code)
        except acbr.CityNotServed:
            city = None
        if city is not None:
            provider, environments, credentials = city.provider, city.environments, city.credentials
            config = {
                "regTrib": reg_trib(p.tax_regime, p.nfse_special_regime),
                "numeracao_automatica": True,
                "ambiente": p.nfse_environment,
            }
            client.configure_nfse(p.cnpj, config)
    except (acbr.AcbrError, OSError, RuntimeError) as error:
        raise acbr.problem(error) from None
    PlatformFiscalSettings.objects.filter(id=1).update(
        acbr_synced_at=now(),
        nfse_provider=provider,
        nfse_city_environments=environments,
        nfse_city_credentials=credentials,
    )


class Settings(View):
    """GET and PUT /v1/platform/fiscal/settings: the issuer and its NFS-e (operators)"""

    openapi_request, openapi_response = "PlatformFiscalSettingsInput", "PlatformFiscalSettings"

    def get(self, request):
        operator(request)
        return answer()

    def put(self, request):
        caller = operator(request)
        body = required(body_of(request))
        if not isinstance(body, dict):
            raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
        confirm = typed(body, "confirmProduction", bool, "true ou false", "") or False
        client = available()
        with transaction.atomic():
            p = load_platform(lock=True)
            before = p.nfse_environment
            e = Errors()
            apply_platform(p, body, e)
            e.check()
            if p.nfse_environment == "producao" and before != "producao" and not confirm:
                raise problems.invalid(
                    "confirmProduction", "Confirme a emissão em produção: as notas terão valor fiscal."
                )
            p.updated_at, p.updated_by = now(), caller.account_id
            p.save()
            audit(
                caller,
                "fiscal.settings_updated",
                "platform_fiscal_settings",
                "1",
                {"nfseEnabled": p.nfse_enabled, "environment": p.nfse_environment},
            )
        with contextlib.suppress(CompanyIncomplete):
            sync_platform(client, caller.account_id)
        return answer()


def clear_certificate(actor) -> None:
    PlatformFiscalSettings.objects.filter(id=1).update(
        certificate_subject=None,
        certificate_cnpj=None,
        certificate_issuer=None,
        certificate_serial=None,
        certificate_thumbprint=None,
        certificate_valid_from=None,
        certificate_valid_until=None,
        certificate_uploaded_at=None,
        certificate_uploaded_by=None,
        updated_at=now(),
        updated_by=actor,
    )


class Certificate(View):
    """PUT /v1/platform/fiscal/certificate: multipart with file (the A1 of decisao.net) and password,
    as PUT /v1/fiscal/certificate; DELETE removes it"""

    openapi_response = "PlatformFiscalSettings"

    def put(self, request):
        caller = operator(request)
        try:
            data, fields = images.upload_parts(request)
        except problems.Problem as error:
            if error.errors and "file" in error.errors:
                raise problems.invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.") from None
            raise
        e = Errors()
        if not data or len(data) > MAX_CERTIFICATE or data[0] != 0x30:
            e.add("file", "Envie o certificado A1 (.pfx ou .p12, até 64 KB).")
        password = fields.get("password") or ""
        if not password:
            e.add("password", "Informe a senha do certificado.")
        elif len(password) > 255:
            e.add("password", "Até 255 caracteres.")
        e.check()
        client = available()
        p = load_platform()
        if p.acbr_synced_at is None:
            try:
                sync_platform(client, caller.account_id)
            except CompanyIncomplete:
                raise problems.Problem(
                    422,
                    "fiscal_company_incomplete",
                    "Emitente incompleto",
                    "Preencha o CNPJ, a razão social, o e-mail e o endereço completo do emitente antes do certificado.",
                ) from None
        cnpj = p.cnpj
        try:
            answer_ = client.put_certificate(cnpj, data, password)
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
        owner = NOT_CNPJ.sub("", str(answer_.get("cpf_cnpj") or "").upper())
        until = moment_of(answer_.get("not_valid_after"))
        refused = ""
        if len(owner) != 14 or owner[:8] != cnpj[:8]:
            refused = f"O certificado é de outro CPF/CNPJ ({owner}). Envie o certificado A1 de {cnpj}."
        elif until is None or moment >= until:
            day = until.astimezone(BRT).strftime("%d/%m/%Y") if until else "?"
            refused = f"O certificado venceu em {day}. Envie um certificado válido."
        if refused:
            try:
                client.delete_certificate(cnpj)
            except (acbr.AcbrError, OSError, RuntimeError) as error:
                raise acbr.problem(error) from None
            clear_certificate(caller.account_id)
            raise problems.invalid("file", refused)
        serial = str(answer_.get("serial_number") or "")[:100]
        with transaction.atomic():
            PlatformFiscalSettings.objects.filter(id=1).update(
                certificate_subject=str(answer_.get("subject_name") or "")[:500],
                certificate_cnpj=owner,
                certificate_issuer=str(answer_.get("issuer_name") or "")[:500],
                certificate_serial=serial,
                certificate_thumbprint=str(answer_.get("thumbprint") or "")[:100],
                certificate_valid_from=moment_of(answer_.get("not_valid_before")),
                certificate_valid_until=until,
                certificate_uploaded_at=moment,
                certificate_uploaded_by=caller.account_id,
                updated_at=moment,
                updated_by=caller.account_id,
            )
            audit(
                caller,
                "fiscal.certificate_uploaded",
                "platform_fiscal_settings",
                "1",
                {"validUntil": optional_instant(until), "serialNumber": serial},
            )
        return answer()

    def delete(self, request):
        caller = operator(request)
        client = available()
        p = load_platform()
        if p.cnpj and p.acbr_synced_at is not None:
            try:
                client.delete_certificate(p.cnpj)
            except acbr.AcbrError as error:
                if error.status != 404:
                    raise acbr.problem(error) from None
            except (OSError, RuntimeError) as error:
                raise acbr.problem(error) from None
        with transaction.atomic():
            clear_certificate(caller.account_id)
            audit(caller, "fiscal.certificate_removed", "platform_fiscal_settings", "1")
        return no_content()


# ---- the NFS-e of an invoice


def company_row(company_id: str):
    from accounts.models import Company

    return Company.objects.filter(id=company_id).first()


def owner_email(company_id: str) -> str | None:
    from accounts.models import Membership

    m = (
        Membership.objects.filter(tenant_id=company_id, status="active", is_owner=True)
        .select_related("user")
        .order_by("user__email")
        .first()
    )
    return m.user.email if m else None


def paid_of(inv: Invoice) -> Decimal:
    """What was paid: the amount received, or the total"""
    return amount_of(inv.paid_amount if inv.paid_amount is not None else inv.total)


def invoice_dps(doc_id, p: PlatformFiscalSettings, inv: Invoice, company, moment: datetime) -> dict:
    """The body of POST /nfse/dps for the invoice: decisao.net the prestador, the company the
    tomador, the paid amount the service"""
    description = p.nfse_description or DEFAULT_DESCRIPTION
    end = inv.period_end - timedelta(seconds=1)
    text = (
        f"{description}\nAssinatura decisao.net, plano {inv.plan.name}, período de "
        f"{inv.period_start.astimezone(BRT):%d/%m/%Y} a {end.astimezone(BRT):%d/%m/%Y}\nFatura {inv.number}"
    )
    competence = inv.paid_at or moment
    trib_mun: dict = {"tribISSQN": 1, "tpRetISSQN": 1}
    if p.nfse_iss_rate is not None:
        trib_mun["pAliq"] = float(p.nfse_iss_rate)
    c_serv: dict = {"cTribNac": p.nfse_national_code, "xDescServ": text[:2000]}
    if p.nfse_municipal_code:
        c_serv["cTribMun"] = p.nfse_municipal_code
    prest: dict = {"CNPJ": p.cnpj}
    if p.nfse_special_regime:
        prest["regTrib"] = {"regEspTrib": p.nfse_special_regime}
    name = (company.legal_name if company and company.legal_name else None) or inv.company_name
    toma: dict = {"CNPJ": inv.company_id, "xNome": name[:300]}
    email = ((company.email if company else None) or owner_email(inv.company_id) or "").strip()
    if email and utf16_len(email) <= 80:
        toma["email"] = email
    if company is not None:
        phone = DIGITS.sub("", company.phone or "")
        if len(phone) >= 10:
            toma["fone"] = phone
        im = (company.municipal_registration or "").strip()
        if im and utf16_len(im) <= 15:
            toma["IM"] = im
        if company.city_ibge_code and company.street:
            address: dict = {
                "endNac": {"cMun": company.city_ibge_code, "CEP": DIGITS.sub("", company.zip_code or "")},
                "xLgr": company.street[:255],
                "nro": ((company.number or "").strip() or "S/N")[:60],
            }
            if (company.complement or "").strip():
                address["xCpl"] = company.complement.strip()[:156]
            if (company.district or "").strip():
                address["xBairro"] = company.district.strip()[:60]
            toma["end"] = address
    inf = {
        "dhEmi": moment.astimezone(BRT).strftime("%Y-%m-%dT%H:%M:%S-03:00"),
        "dCompet": competence.astimezone(BRT).strftime("%Y-%m-%d"),
        "prest": prest,
        "toma": toma,
        "serv": {
            "locPrest": {"cLocPrestacao": p.city_ibge_code},
            "cServ": c_serv,
            "infoCompl": {"xPed": f"Fatura {inv.number}"},
        },
        "valores": {
            "vServPrest": {"vServ": money(paid_of(inv))},
            "trib": {"tribMun": trib_mun, "totTrib": {"indTotTrib": 0}},
        },
    }
    provider = "nacional" if (p.nfse_provider or "").lower() in ("nacional", "padraonacional") else "padrao"
    return {"provedor": provider, "ambiente": p.nfse_environment, "referencia": str(doc_id), "infDPS": inf}


class InvoiceIssued(Exception):
    """The invoice has its NFS-e"""


def queue(p: PlatformFiscalSettings, inv: Invoice, doc_id, actor, moment: datetime) -> None:
    """Writes the pending NFS-e of the paid invoice, in the transaction (the job sends it)"""
    live = PlatformFiscalDocument.objects.filter(invoice_id=inv.id, status__in=(PENDING, AUTHORIZED, CANCELLING))
    if live.exists():
        raise InvoiceIssued
    company = company_row(inv.company_id)
    name = (company.legal_name if company and company.legal_name else None) or inv.company_name
    try:
        with transaction.atomic():
            PlatformFiscalDocument.objects.create(
                id=doc_id,
                company_id=inv.company_id,
                invoice_id=inv.id,
                invoice_number=inv.number,
                kind="nfse",
                environment=p.nfse_environment,
                status=PENDING,
                customer_name=name[:300],
                amount=paid_of(inv),
                request=invoice_dps(doc_id, p, inv, company, moment),
                next_check_at=moment,
                created_at=moment,
                created_by=actor,
                updated_at=moment,
                updated_by=actor,
            )
    except IntegrityError:
        raise InvoiceIssued from None


def queue_invoice_nfse(inv: Invoice, moment: datetime) -> None:
    """Called by billing when an invoice is paid: its NFS-e is written pending, in the same
    transaction, when the emission of the platform is on and complete. Otherwise (or for an invoice
    paid by the credits) nothing is issued; the operator issues it later."""
    if acbr.client() is None:
        return
    p = load_platform()
    if not p.nfse_enabled or missing(p, moment) or paid_of(inv) <= 0:
        return
    with contextlib.suppress(InvoiceIssued):
        queue(p, inv, new_id(), None, moment)


def platform_view(d: PlatformFiscalDocument) -> dict:
    return {**view(d), "companyId": d.company_id}


class IssueInvoiceNFSe(View):
    """POST /v1/platform/invoices/{id}/nfse: the NFS-e of a paid invoice, by the operator (not issued
    when it was paid, or again after a rejection). 202."""

    openapi_response = "PlatformFiscalDocument"

    def post(self, request, id):
        caller = operator(request)
        id_ = path_id(id)
        client = available()
        doc_id = new_id()
        moment = now()
        with transaction.atomic():
            inv = Invoice.objects.select_related("plan").select_for_update(of=("self",)).filter(id=id_).first()
            if inv is None:
                raise problems.not_found()
            if inv.status != "paid":
                raise problems.conflict("invoice_not_paid", f"A fatura {inv.number} não está paga.")
            if paid_of(inv) <= 0:
                raise problems.Problem(
                    422,
                    "fiscal_no_services",
                    "Fatura sem valor",
                    "A fatura foi paga com os créditos: não há valor para a NFS-e.",
                )
            p = load_platform(lock=True)
            if not p.nfse_enabled:
                raise not_ready("A emissão da NFS-e da plataforma não está ligada em Admin › Fiscal.")
            lacks = [PLATFORM_MISSING[m] for m in missing(p, moment)]
            if lacks:
                raise not_ready(
                    "Para emitir a NFS-e da plataforma, falta " + ", ".join(lacks) + ". Complete em Admin › Fiscal."
                )
            try:
                queue(p, inv, doc_id, caller.account_id, moment)
            except InvoiceIssued:
                raise problems.conflict(
                    "fiscal_document_exists", "A fatura já tem uma NFS-e emitida ou em processamento."
                ) from None
            audit(
                caller,
                "fiscal.invoice_nfse_issued",
                "invoice",
                str(inv.id),
                {"document": str(doc_id), "number": inv.number},
            )
        d = check(client, inv.company_id, doc_id, caller.account_id, now(), platform=True)
        return json_response(platform_view(d), 202)


class Documents(View):
    """GET /v1/platform/fiscal-documents: newest first, by status, company and invoice"""

    openapi_response = "PlatformFiscalDocument"

    def get(self, request):
        operator(request)
        origin = origin_of(request)
        page, size = paging(origin)
        query = PlatformFiscalDocument.objects.all()
        status = origin.filled("status")
        if status:
            if status not in (PENDING, AUTHORIZED, REJECTED, FAILED, CANCELLING, CANCELLED):
                raise problems.invalid("status", "Valor inválido.")
            query = query.filter(status=status)
        company = origin.filled("companyId")
        if company:
            query = query.filter(company_id=normalize_cnpj(company))
        invoice = uuid_param(origin, "invoiceId")
        if invoice is not None:
            query = query.filter(invoice_id=invoice)
        total = query.count()
        rows = query.order_by("-created_at", "-id")[page * size : (page + 1) * size]
        return page_response(origin, [platform_view(d) for d in rows], page, size, total)


def document_of(request, id) -> tuple:
    caller = operator(request)
    return caller, platform_of(path_id(id))


class Document(View):
    openapi_response = "PlatformFiscalDocument"

    def get(self, request, id):
        _, d = document_of(request, id)
        return ok(platform_view(d))


class Refresh(View):
    openapi_response = "PlatformFiscalDocument"

    def post(self, request, id):
        caller, d = document_of(request, id)
        client = available()
        return ok(platform_view(check(client, d.company_id, d.id, caller.account_id, now(), platform=True)))


class Cancel(View):
    """POST /v1/platform/fiscal-documents/{id}/cancel: { reason, code }, as the cancellation of a
    company's (after a refund of the invoice, say)"""

    openapi_request, openapi_response = "FiscalDocumentCancel", "PlatformFiscalDocument"

    def post(self, request, id):
        caller, d = document_of(request, id)
        reason, code = cancel_reason(required(body_of(request)))
        d = cancel_document(d, reason, code, caller.account_id)
        audit(
            caller,
            "fiscal.invoice_nfse_cancelled",
            "invoice",
            str(d.invoice_id),
            {"document": str(d.id), "reason": reason},
        )
        return ok(platform_view(d))


def file_view(kind: str):
    class File(View):
        """GET /v1/platform/fiscal-documents/{id}/pdf and /xml"""

        openapi_response = "FiscalFile"

        def get(self, request, id):
            _, d = document_of(request, id)
            return ok(file_of(d, kind))

    return File


def invoice_file_view(kind: str):
    class InvoiceFile(View):
        """GET /v1/billing/invoices/{id}/nfse/pdf and /xml (billing.manage): the latest authorized (or
        cancelled) NFS-e of the company's invoice"""

        openapi_response = "FiscalFile"

        def get(self, request, id):
            _, tenant, id_ = access.start_with_id(request, "billing.manage", id)
            d = (
                PlatformFiscalDocument.objects.filter(
                    Q(invoice_id=id_, company_id=tenant), status__in=(AUTHORIZED, CANCELLING, CANCELLED)
                )
                .order_by("-created_at")
                .first()
            )
            if d is None:
                raise problems.not_found()
            return ok(file_of(d, kind))

    return InvoiceFile


urlpatterns = [
    path("v1/platform/fiscal/settings", Settings.as_view()),
    path("v1/platform/fiscal/certificate", Certificate.as_view()),
    path("v1/platform/fiscal-documents", Documents.as_view()),
    path("v1/platform/fiscal-documents/<str:id>", Document.as_view()),
    path("v1/platform/fiscal-documents/<str:id>/refresh", Refresh.as_view()),
    path("v1/platform/fiscal-documents/<str:id>/cancel", Cancel.as_view()),
    path("v1/platform/fiscal-documents/<str:id>/pdf", file_view("pdf").as_view()),
    path("v1/platform/fiscal-documents/<str:id>/xml", file_view("xml").as_view()),
    path("v1/platform/invoices/<str:id>/nfse", IssueInvoiceNFSe.as_view()),
    path("v1/billing/invoices/<str:id>/nfse/pdf", invoice_file_view("pdf").as_view()),
    path("v1/billing/invoices/<str:id>/nfse/xml", invoice_file_view("xml").as_view()),
]
