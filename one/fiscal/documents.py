"""
The fiscal documents (docs/11 §4, §6), the contract of the Go API (api/internal/fiscal/documents.go):
an NFS-e of a completed service order is kept as pending, sent to the ACBr API with its id as the
referencia, and followed (by the request itself, then by the job every 30 s) until it is authorized,
rejected or an error. Authorized, its XML goes to the storage; the PDF on its first download.
fiscal.issue issues, asks again and sends by e-mail; fiscal.manage cancels; fiscal.read sees.
"""

from __future__ import annotations

import logging
from datetime import datetime, timedelta
from decimal import ROUND_HALF_UP, Decimal

from django.db import IntegrityError, transaction
from django.urls import path

from core import access, images, problems
from core.audit import now
from core.documents import invalid_status
from core.http import (
    body_of,
    date_param,
    json_response,
    no_content,
    ok,
    origin_of,
    page_response,
    paging,
    required,
    uuid_param,
)
from core.ids import new_id
from core.json import instant
from core.resources import View
from core.spec import Errors
from core.text import is_email, utf16_len
from fiscal import acbr
from fiscal.limit import check_plan
from fiscal.models import STATUSES, FiscalDocument, FiscalSettings, PlatformFiscalDocument
from fiscal.views import BRT, DIGITS, NOT_CNPJ, available, company_of, load, missing, synced

log = logging.getLogger("decisao")

PENDING, AUTHORIZED, REJECTED, FAILED = "pending", "authorized", "rejected", "error"
CANCELLING, CANCELLED, DENIED = "cancelling", "cancelled", "denied"
CENT = Decimal("0.01")

# The codes of missing (GET /fiscal/settings) that stop an NFS-e
NFSE_MISSING = {
    "email": "o e-mail da empresa",
    "address": "o endereço completo da empresa",
    "municipalRegistration": "a inscrição municipal",
    "nationalCode": "o código de tributação nacional do serviço",
    "city": "uma cidade atendida pela emissão",
    "prefectureCredentials": "as credenciais da prefeitura",
    "certificate": "o certificado digital",
    "certificateExpired": "um certificado digital dentro da validade",
}


def view(d: FiscalDocument) -> dict:
    return {
        "id": str(d.id),
        "kind": d.kind,
        "environment": d.environment,
        "sourceType": d.source_type,
        "sourceId": str(d.source_id),
        "sourceCode": d.source_code,
        "status": d.status,
        "series": d.series,
        "number": d.number,
        "accessKey": d.access_key,
        "verificationCode": d.verification_code,
        "linkUrl": d.link_url,
        "customerName": d.customer_name,
        "amount": f"{d.amount:.2f}",
        "messages": [
            {
                "code": m.get("codigo", ""),
                "description": m.get("descricao", ""),
                "correction": m.get("correcao") or None,
            }
            for m in d.messages or []
        ],
        "issuedAt": instant(d.issued_at) if d.issued_at else None,
        "authorizedAt": instant(d.authorized_at) if d.authorized_at else None,
        "cancelReason": d.cancel_reason,
        "cancelledAt": instant(d.cancelled_at) if d.cancelled_at else None,
        "createdAt": instant(d.created_at),
    }


def of(tenant: str, id_) -> FiscalDocument:
    d = FiscalDocument.objects.of(tenant).filter(id=id_).first()
    if d is None:
        raise problems.not_found()
    return d


def not_ready(detail: str) -> problems.Problem:
    return problems.Problem(422, "fiscal_not_ready", "Emissão fiscal incompleta", detail)


def money(value: Decimal) -> float:
    """A value of the DPS: a JSON number with 2 places"""
    return float(value.quantize(CENT))


def amount_of(field) -> Decimal:
    return field.amount if hasattr(field, "amount") else Decimal(field)


# ---- the DPS of a service order (docs/11 §6)


def service_code(lines, s: FiscalSettings) -> str:
    """The cTribNac of the services: the one of their service_code (6 digits) when they agree, or the
    default of the settings"""
    code = ""
    for item in lines:
        c = DIGITS.sub("", item.service_code or item.product.service_code or "")
        if len(c) != 6:
            continue
        if code and c != code:
            raise problems.Problem(
                422,
                "fiscal_mixed_services",
                "Serviços de códigos diferentes",
                "Os serviços da OS têm códigos de tributação diferentes, e uma NFS-e tem um só. "
                "Separe-os em ordens de serviço diferentes.",
            )
        code = c
    return code or (s.nfse_national_code or "")


def tomador(customer, address) -> dict | None:
    """The customer of the order: CPF or CNPJ, name and address; None for a person without CPF"""
    document = NOT_CNPJ.sub("", (customer.document or "").upper())
    if not document:
        if customer.person_type == "company":
            raise problems.Problem(
                422,
                "fiscal_customer_document",
                "Cliente sem CNPJ",
                "Informe o CNPJ do cliente no cadastro para emitir a NFS-e.",
            )
        return None
    toma: dict = {"xNome": customer.name[:300]}
    toma["CPF" if len(document) == 11 else "CNPJ"] = document
    email = (customer.email or "").strip()
    if email and utf16_len(email) <= 80:
        toma["email"] = email
    phone = DIGITS.sub("", customer.phone or "")
    if len(phone) >= 10:
        toma["fone"] = phone
    im = (customer.municipal_registration or "").strip()
    if im and utf16_len(im) <= 15:
        toma["IM"] = im
    if address is not None and address.city_ibge_code and address.street:
        end = {
            "endNac": {"cMun": address.city_ibge_code, "CEP": DIGITS.sub("", address.zip_code or "")},
            "xLgr": address.street[:255],
            "nro": ((address.number or "").strip() or "S/N")[:60],
        }
        if (address.complement or "").strip():
            end["xCpl"] = address.complement.strip()[:156]
        if (address.district or "").strip():
            end["xBairro"] = address.district.strip()[:60]
        toma["end"] = end
    return toma


def dps(doc_id, company, s: FiscalSettings, order, moment: datetime) -> tuple[dict, Decimal]:
    """The body of POST /nfse/dps: the services of the order, its discount in proportion, the
    customer as the tomador"""
    from registers.models import PartnerAddress
    from services.models import ServiceOrderEquipment, ServiceOrderItem

    lines = list(
        ServiceOrderItem.objects.of(order.tenant_id)
        .filter(service_order_id=order.id, kind="service")
        .select_related("product")
        .order_by("line")
    )
    code = service_code(lines, s)
    gross = discount = Decimal(0)
    described = []
    for item in lines:
        gross += (item.quantity * amount_of(item.unit_price)).quantize(CENT, ROUND_HALF_UP)
        discount += amount_of(item.discount_amount)
        described.append(f"{item.quantity.normalize():f} x {item.description}")
    # The discount of the order falls on the services in proportion to them
    products, services = amount_of(order.subtotal_products), amount_of(order.subtotal_services)
    order_discount = amount_of(order.discount_amount)
    if order_discount > 0 and products + services > 0:
        discount += (order_discount * services / (products + services)).quantize(CENT, ROUND_HALF_UP)
    total = gross - discount
    if total <= 0:
        raise problems.Problem(
            422,
            "fiscal_no_services",
            "Sem serviços",
            "A OS não tem serviços com valor: a NFS-e é dos serviços (as peças vão na NF-e).",
        )
    description = f"OS {order.code}\n" + "\n".join(described)
    equipment = (
        ServiceOrderEquipment.objects.of(order.tenant_id)
        .filter(service_order_id=order.id)
        .order_by("created_at", "id")
        .first()
    )
    if equipment is not None:
        text = " ".join(x for x in (equipment.equipment_type, equipment.brand, equipment.model) if x)
        if equipment.serial_number:
            text += ", série " + equipment.serial_number
        description += "\nEquipamento: " + text
    completed = order.completed_at or moment
    trib_mun: dict = {"tribISSQN": 1, "tpRetISSQN": 1}
    if s.nfse_iss_rate is not None:
        trib_mun["pAliq"] = float(s.nfse_iss_rate)
    valores: dict = {
        "vServPrest": {"vServ": money(gross)},
        "trib": {"tribMun": trib_mun, "totTrib": {"indTotTrib": 0}},
    }
    if discount > 0:
        valores["vDescCondIncond"] = {"vDescIncond": money(discount)}
    c_serv: dict = {"cTribNac": code, "xDescServ": description[:2000]}
    if s.nfse_municipal_code:
        c_serv["cTribMun"] = s.nfse_municipal_code
    prest: dict = {"CNPJ": company.id}
    if s.nfse_special_regime:
        prest["regTrib"] = {"regEspTrib": s.nfse_special_regime}
    inf: dict = {
        "dhEmi": moment.astimezone(BRT).strftime("%Y-%m-%dT%H:%M:%S-03:00"),
        "dCompet": completed.astimezone(BRT).strftime("%Y-%m-%d"),
        "prest": prest,
        "serv": {
            "locPrest": {"cLocPrestacao": company.city_ibge_code or ""},
            "cServ": c_serv,
            "infoCompl": {"xPed": order.code},
        },
        "valores": valores,
    }
    # The default address, else the billing one, else the main one
    addresses = PartnerAddress.objects.of(order.tenant_id).filter(partner_id=order.customer_id, country="BR")
    chosen = sorted(
        addresses.order_by("created_at", "id"), key=lambda a: (not a.is_default, a.kind != "billing", a.kind != "main")
    )
    toma = tomador(order.customer, chosen[0] if chosen else None)
    if toma is not None:
        inf["toma"] = toma
    provider = "nacional" if (s.nfse_provider or "").lower() in ("nacional", "padraonacional") else "padrao"
    body = {"provedor": provider, "ambiente": s.nfse_environment, "referencia": str(doc_id), "infDPS": inf}
    return body, total


class IssueNFSe(View):
    """POST /v1/service-orders/{id}/nfse: the NFS-e of the services of a completed (or delivered)
    order. 202 with the document: pending, or final if the ACBr API answered so."""

    openapi_response = "FiscalDocument"

    def post(self, request, id):
        from services.models import ServiceOrder

        caller, tenant, order_id = access.start_with_id(request, "fiscal.issue", id)
        # The order of another company is not found, before anything else is said
        if not ServiceOrder.objects.of(tenant).filter(id=order_id).exists():
            raise problems.not_found()
        client = available()
        company = company_of(tenant)
        s = load(tenant)
        if not s.nfse_enabled:
            raise not_ready("A emissão de NFS-e não está ligada em Configurações › Fiscal.")
        lacks = [NFSE_MISSING[m] for m in missing(company, s, now()) if m in NFSE_MISSING]
        if lacks:
            raise not_ready("Para emitir a NFS-e, falta " + ", ".join(lacks) + ". Complete em Configurações › Fiscal.")
        synced(client, tenant, caller.user_id)
        doc_id = new_id()
        moment = now()
        try:
            with transaction.atomic():
                order = ServiceOrder.objects.of(tenant).select_related("customer").get(id=order_id)
                if order.status not in ("completed", "delivered"):
                    raise invalid_status(order.status, "emitir a NFS-e de")
                check_plan(tenant, moment)
                body, total = dps(doc_id, company, s, order, moment)
                FiscalDocument.objects.create(
                    tenant_id=tenant,
                    id=doc_id,
                    kind="nfse",
                    environment=s.nfse_environment,
                    source_type="service_order",
                    source_id=order.id,
                    source_code=order.code,
                    status=PENDING,
                    customer_name=order.customer.name,
                    amount=total,
                    request=body,
                    next_check_at=moment,
                    created_at=moment,
                    created_by=caller.user_id,
                    updated_at=moment,
                    updated_by=caller.user_id,
                )
        except IntegrityError:
            raise problems.conflict(
                "fiscal_document_exists", "A OS já tem uma NFS-e emitida ou em processamento."
            ) from None
        d = check(client, tenant, doc_id, caller.user_id, now())
        return json_response(view(d), 202)


# ---- following a document


def nfse_status(status: str) -> str:
    return {
        "autorizada": AUTHORIZED,
        "negada": REJECTED,
        "cancelada": CANCELLED,
        "substituida": CANCELLED,
        "erro": FAILED,
    }.get(status, PENDING)


def refused(error: Exception) -> acbr.AcbrError | None:
    """An answer of the ACBr API that sending again would not change: a 4xx but 401 and 429"""
    if isinstance(error, acbr.AcbrError) and 400 <= error.status < 500 and error.status not in (401, 429):
        return error
    return None


def parse_instant(text) -> datetime | None:
    if not text:
        return None
    try:
        return datetime.fromisoformat(str(text).replace("Z", "+00:00"))
    except ValueError:
        return None


def apply_nfse(d: FiscalDocument, n: dict, moment: datetime) -> None:
    if n.get("id"):
        d.acbr_id = n["id"]
    before = d.status
    d.status = nfse_status(n.get("status", ""))
    if n.get("numero"):
        d.number = n["numero"]
    if (n.get("DPS") or {}).get("serie"):
        d.series = n["DPS"]["serie"]
    if n.get("codigo_verificacao"):
        d.verification_code = n["codigo_verificacao"]
    if n.get("link_url"):
        d.link_url = n["link_url"]
    issued = parse_instant(n.get("data_emissao"))
    if issued is not None:
        d.issued_at = issued
    if n.get("mensagens") is not None:
        d.messages = n["mensagens"]
    if d.status == AUTHORIZED and before != AUTHORIZED:
        d.authorized_at = moment
    if d.status == CANCELLED and d.cancelled_at is None:
        d.cancelled_at = moment


def apply_cancellation(d: FiscalDocument, c: dict, moment: datetime) -> None:
    if c.get("mensagens") is not None:
        d.messages = c["mensagens"]
    if c.get("status") == "concluido":
        d.status, d.cancelled_at = CANCELLED, moment
    elif c.get("status") in ("rejeitado", "erro"):
        d.status, d.cancel_requested_at, d.cancel_reason = AUTHORIZED, None, None


def following(d: FiscalDocument, moment: datetime) -> datetime | None:
    """When to ask the ACBr API again: every 30 s in the first hour, then every 10 min"""
    if d.status not in (PENDING, CANCELLING):
        return None
    since = d.cancel_requested_at or d.created_at
    return moment + (timedelta(minutes=10) if moment - since > timedelta(hours=1) else timedelta(seconds=30))


def keep(client: acbr.Acbr, d: FiscalDocument, kind: str) -> None:
    """Downloads the PDF or the XML of an authorized nota into the storage; a failure leaves it for
    the next download"""
    if not d.acbr_id:
        return
    try:
        data = client.file(d.kind, d.acbr_id, kind)
    except (acbr.AcbrError, OSError, RuntimeError) as error:
        log.warning("The file of a fiscal document was not downloaded: %s %s %s", d.id, kind, error)
        return
    key = f"{d.tenant_id}/fiscal/{d.kind}/{d.id}.{kind}"
    if getattr(d, "platform", False):
        key = f"platform/fiscal/{d.kind}/{d.id}.{kind}"
    try:
        images.put(key, data, "application/xml" if kind == "xml" else "application/pdf")
    except Exception as error:  # noqa: BLE001 (any failure of the storage leaves it for later)
        log.warning("The file of a fiscal document was not stored: %s %s %s", d.id, kind, error)
        return
    if kind == "xml":
        d.xml_path = key
    else:
        d.pdf_path = key


def platform_of(id_, company: str = "") -> PlatformFiscalDocument:
    """A NFS-e of decisao.net (of the company, when given)"""
    query = PlatformFiscalDocument.objects.filter(id=id_)
    if company:
        query = query.filter(company_id=company)
    d = query.first()
    if d is None:
        raise problems.not_found()
    return d


def check(client: acbr.Acbr, tenant: str, id_, actor, moment: datetime, platform: bool = False) -> FiscalDocument:
    """Asks the ACBr API about a pending or cancelling document and keeps the answer: the first
    sending (or a sending again, when it never reached it), the nota, its cancellation. After 24 h
    without an answer the document is an error (a cancellation goes back to authorized). platform: a
    document of platform_fiscal_document."""
    d = platform_of(id_) if platform else of(tenant, id_)
    if d.status not in (PENDING, CANCELLING):
        return d
    before = d.status
    try:
        if d.kind == "nfe":
            from fiscal.nfe import check_nfe

            check_nfe(client, d, moment)
        elif d.status == PENDING and not d.acbr_id:
            apply_nfse(d, client.issue_nfse(d.request), moment)
        elif d.status == PENDING:
            apply_nfse(d, client.nfse(d.acbr_id), moment)
        else:
            apply_cancellation(d, client.nfse_cancellation(d.acbr_id), moment)
    except (acbr.AcbrError, OSError, RuntimeError) as error:
        e = refused(error)
        if e is not None:
            # What the ACBr API refuses stays refused: the document is an error with its message
            d.messages = [{"codigo": e.code, "descricao": e.message}]
            if d.status == CANCELLING:
                d.status, d.cancel_requested_at, d.cancel_reason = AUTHORIZED, None, None
            else:
                d.status = FAILED
            if e.status == 402:
                log.error("ACBr API: no credits %s %s", e.code, e.message)
        else:
            # Not reached, or not answered: asked again later
            log.warning("A fiscal document was not checked: %s %s", d.id, error)
    if d.status in (PENDING, CANCELLING) and moment - (d.cancel_requested_at or d.created_at) > timedelta(hours=24):
        d.messages = [{"codigo": "timeout", "descricao": "Sem resposta da SEFAZ ou da prefeitura em 24 horas."}]
        if d.status == CANCELLING:
            d.status, d.cancel_requested_at, d.cancel_reason = AUTHORIZED, None, None
        else:
            d.status = FAILED
    if d.status == AUTHORIZED and before != AUTHORIZED and not d.xml_path:
        keep(client, d, "xml")
    d.next_check_at = following(d, moment)
    d.updated_at, d.updated_by = moment, actor
    d.save()
    return d


def poll(moment: datetime | None = None) -> int:
    """The job of the documents (every 30 s): the pending and the cancelling whose time came, and
    the pending events (docs/11 §11.4), oldest first"""
    client = acbr.client()
    if client is None:
        return 0
    moment = moment or now()
    due = [
        (at, False, tenant, id_)
        for at, tenant, id_ in FiscalDocument.objects.filter(
            status__in=(PENDING, CANCELLING), next_check_at__lte=moment
        )
        .order_by("next_check_at")
        .values_list("next_check_at", "tenant_id", "id")[:50]
    ]
    due += [
        (at, True, company, id_)
        for at, company, id_ in PlatformFiscalDocument.objects.filter(
            status__in=(PENDING, CANCELLING), next_check_at__lte=moment
        )
        .order_by("next_check_at")
        .values_list("next_check_at", "company_id", "id")[:50]
    ]
    from fiscal.events import check_event, due_events

    due += [(at, "event", tenant, id_) for at, tenant, id_ in due_events(moment, 50)]
    due = sorted(due, key=lambda x: x[0])[:50]
    for _, platform, tenant, id_ in due:
        if platform == "event":
            check_event(client, tenant, id_, None, moment)
        else:
            check(client, tenant, id_, None, moment, platform)
    return len(due)


# ---- the routes of a document


class Documents(View):
    """GET /v1/fiscal-documents: newest first, by kind, status, source and period"""

    openapi_response = "[FiscalDocument]"
    openapi_query = [
        ("kind", "nfe ou nfse"),
        ("status", ", ".join(STATUSES)),
        ("sourceType", "service_order ou sales_order"),
        ("sourceId", "A OS ou a venda"),
        ("from", "Criadas a partir do dia (yyyy-MM-dd)"),
        ("to", "Criadas até o dia (yyyy-MM-dd)"),
    ]

    def get(self, request):
        _, tenant = access.start(request, "fiscal.read")
        origin = origin_of(request)
        page, size = paging(origin)
        query = FiscalDocument.objects.of(tenant)
        e = Errors()
        allowed = {"kind": ("nfe", "nfse"), "status": STATUSES, "sourceType": ("service_order", "sales_order")}
        columns = {"kind": "kind", "status": "status", "sourceType": "source_type"}
        for name, values in allowed.items():
            value = origin.filled(name)
            if value is None:
                continue
            if value not in values:
                e.add(name, "Valor inválido.")
                continue
            query = query.filter(**{columns[name]: value})
        source = uuid_param(origin, "sourceId")
        if source is not None:
            query = query.filter(source_id=source)
        start = date_param(origin, "from")
        if start is not None:
            query = query.filter(created_at__gte=datetime(start.year, start.month, start.day, tzinfo=BRT))
        end = date_param(origin, "to")
        if end is not None:
            query = query.filter(created_at__lt=datetime(end.year, end.month, end.day, tzinfo=BRT) + timedelta(days=1))
        e.check()
        total = query.count()
        rows = query.order_by("-created_at", "-id")[page * size : page * size + size]
        return page_response(origin, [view(d) for d in rows], page, size, total)


class Document(View):
    openapi_response = "FiscalDocument"

    def get(self, request, id):
        from fiscal.events import full_view

        _, tenant, id_ = access.start_with_id(request, "fiscal.read", id)
        return ok(full_view(of(tenant, id_)))


class Refresh(View):
    """POST /v1/fiscal-documents/{id}/refresh: the ACBr API asked now"""

    openapi_response = "FiscalDocument"

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "fiscal.issue", id)
        of(tenant, id_)
        client = available()
        return ok(view(check(client, tenant, id_, caller.user_id, now())))


class Cancel(View):
    """POST /v1/fiscal-documents/{id}/cancel: an authorized nota, with the reason (15 to 255
    characters) and the code where the prefecture asks one"""

    openapi_request, openapi_response = "FiscalDocumentCancel", "FiscalDocument"

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "fiscal.manage", id)
        # The document of another company is not found, whatever the body
        d = of(tenant, id_)
        reason, code = cancel_reason(required(body_of(request)))
        return ok(view(cancel_document(d, reason, code, caller.user_id)))


def cancel_reason(body) -> tuple[str, str]:
    """The reason (15 to 255 characters) and the code (up to 10) of a cancellation"""
    if not isinstance(body, dict):
        raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
    e = Errors()
    reason = body.get("reason")
    reason = reason.strip() if isinstance(reason, str) else ""
    if not 15 <= utf16_len(reason) <= 255:
        e.add("reason", "O motivo tem de 15 a 255 caracteres.")
    code = body.get("code")
    code = code.strip() if isinstance(code, str) else ""
    if utf16_len(code) > 10:
        e.add("code", "Até 10 caracteres.")
    e.check()
    return reason, code


def cancel_document(d, reason: str, code: str, actor):
    """Asks the cancellation of an authorized nota; its refusal is 422 fiscal_rejected"""
    if d.status != AUTHORIZED or not d.acbr_id:
        raise invalid_status(d.status, "cancelar")
    moment = now()
    # The SEFAZ takes the cancellation of an NF-e up to 24 h after its authorization
    if d.kind == "nfe" and d.authorized_at and moment - d.authorized_at > timedelta(hours=24):
        raise problems.Problem(
            422,
            "fiscal_cancel_expired",
            "Prazo de cancelamento encerrado",
            "A NF-e só pode ser cancelada até 24 horas depois da autorização. Depois disso, emita uma NF-e de "
            "devolução ou procure a SEFAZ do estado.",
        )
    client = available()
    d.cancel_reason, d.cancel_requested_at, d.status = reason, moment, CANCELLING
    try:
        if d.kind == "nfe":
            from fiscal.nfe import apply_nfe_cancellation

            event = client.cancel_nfe(d.acbr_id, reason)
            apply_nfe_cancellation(d, event, moment)
            messages = acbr.event_messages(event) or []
        else:
            answer = client.cancel_nfse(d.acbr_id, code, reason)
            apply_cancellation(d, answer, moment)
            messages = answer.get("mensagens") or []
    except (acbr.AcbrError, OSError, RuntimeError) as error:
        raise acbr.problem(error) from None
    if d.status == AUTHORIZED:
        # Refused by the SEFAZ or the prefecture: its messages, and the nota stays authorized
        said = [f"{m.get('codigo', '')} {m.get('descricao', '')}".strip() for m in messages]
        detail = "A SEFAZ recusou o cancelamento." if d.kind == "nfe" else "A prefeitura recusou o cancelamento."
        if said:
            detail += " " + "; ".join(said)
        raise problems.Problem(422, "fiscal_rejected", "Cancelamento recusado", detail)
    d.next_check_at = following(d, moment)
    d.updated_at, d.updated_by = moment, actor
    d.save()
    return d


class Email(View):
    """POST /v1/fiscal-documents/{id}/email: the nota sent by the ACBr API to the addresses given, or
    to the e-mail of the customer"""

    openapi_request = "FiscalDocumentEmail"

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "fiscal.issue", id)
        body = body_of(request) or {}
        if not isinstance(body, dict):
            raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
        emails = body.get("emails") or []
        if not isinstance(emails, list):
            raise problems.bad_request("JSON inválido: o valor de 'emails' deve ser uma lista.")
        d = of(tenant, id_)
        e = Errors()
        if len(emails) > 5:
            e.add("emails", "Até 5 endereços.")
        for i, address in enumerate(emails):
            if not isinstance(address, str) or not is_email(address):
                e.add(f"emails[{i}]", "E-mail inválido.")
        e.check()
        if d.status != AUTHORIZED or not d.acbr_id:
            raise invalid_status(d.status, "enviar por e-mail")
        client = available()
        try:
            client.email(d.kind, d.acbr_id, emails)
        except (acbr.AcbrError, OSError, RuntimeError) as error:
            raise acbr.problem(error) from None
        return no_content()


def file_view(kind: str):
    class File(View):
        """GET /v1/fiscal-documents/{id}/pdf and /xml: a link to the file in the storage, downloaded
        from the ACBr API the first time"""

        openapi_response = "FiscalFile"

        def get(self, request, id):
            _, tenant, id_ = access.start_with_id(request, "fiscal.read", id)
            return ok(file_of(of(tenant, id_), kind))

    return File


def file_of(d, kind: str) -> dict:
    """The link of the PDF or the XML of an authorized nota, downloaded into the storage the first
    time"""
    if d.status not in (AUTHORIZED, CANCELLING, CANCELLED) or not d.acbr_id:
        raise invalid_status(d.status, "baixar")
    key = d.xml_path if kind == "xml" else d.pdf_path
    if not key:
        keep(available(), d, kind)
        key = d.xml_path if kind == "xml" else d.pdf_path
        if not key:
            raise problems.Problem(
                502,
                "fiscal_provider_error",
                "Falha na ACBr API",
                "O arquivo da nota não pôde ser baixado agora. Tente de novo em instantes.",
            )
        type(d).objects.filter(id=d.id).update(**{f"{kind}_path": key})
    name = f"{d.kind}-" + (d.number or d.source_code)
    return {"url": images.presigned(key), "fileName": f"{name}.{kind}"}


urlpatterns = [
    path("v1/service-orders/<str:id>/nfse", IssueNFSe.as_view()),
    path("v1/fiscal-documents", Documents.as_view()),
    path("v1/fiscal-documents/<str:id>", Document.as_view()),
    path("v1/fiscal-documents/<str:id>/refresh", Refresh.as_view()),
    path("v1/fiscal-documents/<str:id>/cancel", Cancel.as_view()),
    path("v1/fiscal-documents/<str:id>/email", Email.as_view()),
    path("v1/fiscal-documents/<str:id>/pdf", file_view("pdf").as_view()),
    path("v1/fiscal-documents/<str:id>/xml", file_view("xml").as_view()),
]
