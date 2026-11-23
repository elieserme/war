"""
The events of the NF-e (docs/11 §11.4): the carta de correção (CC-e) of an authorized NF-e and the
inutilização of numbers never used. Each is kept as pending, sent to the ACBr API by the request and
followed by the job of the documents until the SEFAZ registers or rejects it. Ported from the Go
API's internal/fiscal/events.go.
"""

from __future__ import annotations

import logging
from datetime import datetime, timedelta

from django.db import transaction
from django.db.models import Q
from django.urls import path

from core import access, images, problems
from core.audit import now
from core.documents import invalid_status
from core.http import body_of, created, ok, origin_of, page_response, paging, required
from core.ids import new_id
from core.json import instant
from core.resources import View
from core.spec import Errors
from core.text import utf16_len
from fiscal import acbr
from fiscal.documents import AUTHORIZED, FAILED, PENDING, REJECTED, not_ready, of, refused, view
from fiscal.limit import check_plan
from fiscal.models import FiscalDocument, FiscalEvent
from fiscal.views import BRT, available, company_of, load, missing, synced

log = logging.getLogger("decisao")

REGISTERED = "registered"


def event_view(e: FiscalEvent) -> dict:
    out = {
        "id": str(e.id),
        "kind": e.kind,
        "environment": e.environment,
        "status": e.status,
        "text": e.text,
        "protocol": e.protocol,
        "messages": [
            {
                "code": m.get("codigo", ""),
                "description": m.get("descricao", ""),
                "correction": m.get("correcao") or None,
            }
            for m in e.messages or []
        ],
        "createdAt": instant(e.created_at),
    }
    if e.kind == "correction":
        out.update(documentId=str(e.document_id), sequence=e.sequence)
    else:
        out.update(series=e.series, start=e.number_start, end=e.number_end, year=e.year)
    return out


def event_of(tenant: str, id_) -> FiscalEvent:
    e = FiscalEvent.objects.of(tenant).filter(id=id_).first()
    if e is None:
        raise problems.not_found()
    return e


def event_status(status: str) -> str:
    return {"registrado": REGISTERED, "rejeitado": REJECTED, "erro": FAILED}.get(status, PENDING)


def apply_event(e: FiscalEvent, answer: dict) -> None:
    if answer.get("id"):
        e.acbr_id = answer["id"]
    e.status = event_status(answer.get("status", ""))
    said = acbr.event_messages(answer)
    if said is not None:
        e.messages = said
    if answer.get("numero_protocolo"):
        e.protocol = answer["numero_protocolo"]
    if e.kind == "correction" and (answer.get("numero_sequencial") or 0) > 0:
        e.sequence = answer["numero_sequencial"]


def following_event(e: FiscalEvent, moment: datetime) -> datetime | None:
    """When to ask the ACBr API again: every 30 s in the first hour, then every 10 min"""
    if e.status != PENDING:
        return None
    return moment + (timedelta(minutes=10) if moment - e.created_at > timedelta(hours=1) else timedelta(seconds=30))


def check_event(client: acbr.Acbr, tenant: str, id_, actor, moment: datetime) -> FiscalEvent:
    """Sends a pending event never sent (with the NF-e or the numbers) or asks the ACBr API about
    it, and keeps the answer; after 24 h without one it is an error"""
    e = FiscalEvent.objects.of(tenant).select_related("document").get(id=id_)
    if e.status != PENDING:
        return e
    try:
        if not e.acbr_id and e.kind == "correction":
            answer = client.correct_nfe(e.document.acbr_id or "", e.text)
        elif not e.acbr_id:
            answer = client.inutilize(
                {
                    "ambiente": e.environment,
                    "cnpj": tenant,
                    "ano": e.year % 100,
                    "serie": e.series,
                    "numero_inicial": e.number_start,
                    "numero_final": e.number_end,
                    "justificativa": e.text,
                }
            )
        elif e.kind == "correction":
            answer = client.nfe_event(e.acbr_id)
        else:
            answer = client.inutilization(e.acbr_id)
        apply_event(e, answer)
    except (acbr.AcbrError, OSError, RuntimeError) as error:
        r = refused(error)
        if r is not None:
            e.messages, e.status = [{"codigo": r.code, "descricao": r.message}], FAILED
        else:
            log.warning("A fiscal event was not checked: %s %s", e.id, error)
    if e.status == PENDING and moment - e.created_at > timedelta(hours=24):
        e.messages, e.status = [{"codigo": "timeout", "descricao": "Sem resposta da SEFAZ em 24 horas."}], FAILED
    e.next_check_at = following_event(e, moment)
    e.updated_at, e.updated_by = moment, actor
    e.save()
    return e


def rejected_event(e: FiscalEvent, title: str, detail: str) -> problems.Problem:
    """422 fiscal_rejected with what the SEFAZ said"""
    said = [f"{m.get('codigo', '')} {m.get('descricao', '')}".strip() for m in e.messages or []]
    if said:
        detail += " " + "; ".join(said)
    return problems.Problem(422, "fiscal_rejected", title, detail)


def full_view(d: FiscalDocument) -> dict:
    """The document with its corrections (an NF-e), for the reading of one"""
    out = view(d)
    if d.kind == "nfe":
        events = FiscalEvent.objects.of(d.tenant_id).filter(document_id=d.id).order_by("created_at", "id")
        out["corrections"] = [event_view(e) for e in events]
    return out


class Correction(View):
    """POST /v1/fiscal-documents/{id}/correction: a CC-e of an authorized NF-e"""

    openapi_request, openapi_response = "FiscalCorrectionRequest", "FiscalDocument"

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "fiscal.issue", id)
        d = of(tenant, id_)
        body = required(body_of(request))
        text = body.get("text")
        text = text.strip() if isinstance(text, str) else ""
        if not 15 <= utf16_len(text) <= 1000:
            raise problems.invalid("text", "A correção tem de 15 a 1000 caracteres.")
        if any(ch in text for ch in "\r\n\t"):
            raise problems.invalid("text", "A correção é uma linha só, sem quebras.")
        if d.kind != "nfe":
            raise problems.Problem(
                422,
                "fiscal_correction_nfse",
                "NFS-e sem carta de correção",
                "A NFS-e não tem carta de correção: cancele e emita outra, se a prefeitura permitir.",
            )
        if d.status != AUTHORIZED or not d.acbr_id:
            raise invalid_status(d.status, "corrigir")
        client = available()
        event_id, moment = new_id(), now()
        with transaction.atomic():
            # The NF-e locked: two corrections at the same time have different sequences
            FiscalDocument.objects.of(tenant).select_for_update().get(id=d.id)
            sent = FiscalEvent.objects.of(tenant).filter(document_id=d.id, status__in=(PENDING, REGISTERED)).count()
            if sent >= 20:
                raise problems.Problem(
                    422,
                    "fiscal_correction_limit",
                    "Limite de cartas de correção",
                    "A NF-e já tem 20 cartas de correção, o máximo da SEFAZ.",
                )
            check_plan(tenant, moment)
            FiscalEvent.objects.create(
                tenant_id=tenant,
                id=event_id,
                kind="correction",
                environment=d.environment,
                document_id=d.id,
                sequence=sent + 1,
                text=text,
                status=PENDING,
                next_check_at=moment,
                created_at=moment,
                created_by=caller.user_id,
                updated_at=moment,
                updated_by=caller.user_id,
            )
        e = check_event(client, tenant, event_id, caller.user_id, now())
        if e.status in (REJECTED, FAILED):
            raise rejected_event(e, "Carta de correção recusada", "A SEFAZ recusou a carta de correção.")
        return ok(full_view(d))


def whole(body: dict, name: str, e: Errors) -> int | None:
    value = body.get(name)
    if value is None:
        return None
    if isinstance(value, bool) or not isinstance(value, int):
        e.add(name, "Deve ser um número inteiro.")
        return None
    return value


class Inutilizations(View):
    """GET /v1/fiscal/inutilizations (newest first) and POST: numbers of NF-e never used,
    inutilized at the SEFAZ in the environment of the NF-e"""

    openapi_request = "FiscalInutilizationRequest"
    openapi_response = {"GET": "[FiscalEvent]", "POST": "FiscalEvent"}
    openapi_created = True

    def get(self, request):
        _, tenant = access.start(request, "fiscal.read")
        origin = origin_of(request)
        page, size = paging(origin)
        query = FiscalEvent.objects.of(tenant).filter(kind="inutilization")
        total = query.count()
        rows = query.order_by("-created_at", "-id")[page * size : page * size + size]
        return page_response(origin, [event_view(e) for e in rows], page, size, total)

    def post(self, request):
        caller, tenant = access.start(request, "fiscal.manage")
        body = required(body_of(request))
        e = Errors()
        series, start, end = whole(body, "series", e), whole(body, "start", e), whole(body, "end", e)
        if series is not None and not 0 <= series <= 999:
            e.add("series", "A série vai de 0 a 999.")
        if start is None or start < 1:
            e.add("start", "Informe o primeiro número (a partir de 1).")
        if end is None or end < 1:
            e.add("end", "Informe o último número.")
        elif start is not None and end < start:
            e.add("end", "O último número não pode ser menor que o primeiro.")
        elif start is not None and end - start >= 1000:
            e.add("end", "No máximo 1000 números de uma vez.")
        reason = body.get("reason")
        reason = reason.strip() if isinstance(reason, str) else ""
        if not 15 <= utf16_len(reason) <= 255:
            e.add("reason", "O motivo tem de 15 a 255 caracteres.")
        e.check()
        client = available()
        company = company_of(tenant)
        s = load(tenant)
        if not s.nfe_enabled:
            raise not_ready("A emissão de NF-e não está ligada em Configurações › Fiscal.")
        from fiscal.nfe import NFE_MISSING

        lacks = [NFE_MISSING[m] for m in missing(company, s, now()) if m in NFE_MISSING]
        if lacks:
            raise not_ready(
                "Para inutilizar números, falta " + ", ".join(lacks) + ". Complete em Configurações › Fiscal."
            )
        synced(client, tenant, caller.user_id)
        event_id, moment = new_id(), now()
        with transaction.atomic():
            # The settings locked: no NF-e takes one of these numbers meanwhile
            s = load(tenant, lock=True)
            series = s.nfe_series if series is None else series
            if series == s.nfe_series:
                following = (
                    s.nfe_next_number_producao if s.nfe_environment == "producao" else s.nfe_next_number_homologacao
                )
                if end >= following:
                    last = f"o último é o {following - 1}" if following > 1 else "nenhum número foi usado ainda"
                    raise problems.invalid("end", "Só números que a numeração já passou: " + last + ".")
            numbers = (
                FiscalDocument.objects.of(tenant)
                .filter(
                    kind="nfe",
                    environment=s.nfe_environment,
                    series=str(series),
                    status__in=(PENDING, AUTHORIZED, "cancelling", "cancelled", "denied"),
                )
                .values_list("number", flat=True)
            )
            used = sorted(int(n) for n in numbers if n and n.isdigit() and start <= int(n) <= end)
            if used:
                raise problems.invalid("start", f"O número {used[0]} já é de uma NF-e.")
            taken = (
                FiscalEvent.objects.of(tenant)
                .filter(
                    kind="inutilization",
                    environment=s.nfe_environment,
                    series=series,
                    status__in=(PENDING, REGISTERED),
                )
                .filter(Q(number_start__lte=end) & Q(number_end__gte=start))
                .exists()
            )
            if taken:
                raise problems.invalid("start", "Parte desses números já foi inutilizada.")
            check_plan(tenant, moment)
            FiscalEvent.objects.create(
                tenant_id=tenant,
                id=event_id,
                kind="inutilization",
                environment=s.nfe_environment,
                series=series,
                number_start=start,
                number_end=end,
                year=moment.astimezone(BRT).year,
                text=reason,
                status=PENDING,
                next_check_at=moment,
                created_at=moment,
                created_by=caller.user_id,
                updated_at=moment,
                updated_by=caller.user_id,
            )
        ev = check_event(client, tenant, event_id, caller.user_id, now())
        if ev.status in (REJECTED, FAILED):
            raise rejected_event(ev, "Inutilização recusada", "A SEFAZ recusou a inutilização.")
        return created(event_view(ev), f"/v1/fiscal-events/{ev.id}")


class RefreshEvent(View):
    """POST /v1/fiscal-events/{id}/refresh: the ACBr API asked now"""

    openapi_response = "FiscalEvent"

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "fiscal.issue", id)
        event_of(tenant, id_)
        client = available()
        return ok(event_view(check_event(client, tenant, id_, caller.user_id, now())))


def event_file_view(kind: str):
    class EventFile(View):
        """GET /v1/fiscal-events/{id}/pdf and /xml: a link to the file of a registered event in the
        storage, downloaded from the ACBr API the first time"""

        openapi_response = "FiscalFile"

        def get(self, request, id):
            _, tenant, id_ = access.start_with_id(request, "fiscal.read", id)
            e = event_of(tenant, id_)
            if e.status != REGISTERED or not e.acbr_id:
                raise invalid_status(e.status, "baixar")
            key = e.xml_path if kind == "xml" else e.pdf_path
            if not key:
                client = available()
                base = "/nfe/inutilizacoes/" if e.kind == "inutilization" else "/nfe/eventos/"
                try:
                    data = client.event_file(base, e.acbr_id, kind)
                except (acbr.AcbrError, OSError, RuntimeError) as error:
                    log.warning("The file of a fiscal event was not downloaded: %s %s %s", e.id, kind, error)
                    raise problems.Problem(
                        502,
                        "fiscal_provider_error",
                        "Falha na ACBr API",
                        "O arquivo não pôde ser baixado agora. Tente de novo em instantes.",
                    ) from None
                key = f"{tenant}/fiscal/event/{e.id}.{kind}"
                images.put(key, data, "application/xml" if kind == "xml" else "application/pdf")
                FiscalEvent.objects.of(tenant).filter(id=e.id).update(**{f"{kind}_path": key})
            name = f"inutilizacao-{e.number_start}-{e.number_end}"
            if e.kind == "correction":
                name = f"cce-{e.sequence}"
            return ok({"url": images.presigned(key), "fileName": f"{name}.{kind}"})

    return EventFile


def due_events(moment: datetime, limit: int) -> list:
    """The pending events whose time came, for the job: (when, tenant, id)"""
    return list(
        FiscalEvent.objects.filter(status=PENDING, next_check_at__lte=moment)
        .order_by("next_check_at")
        .values_list("next_check_at", "tenant_id", "id")[:limit]
    )


urlpatterns = [
    path("v1/fiscal-documents/<str:id>/correction", Correction.as_view()),
    path("v1/fiscal/inutilizations", Inutilizations.as_view()),
    path("v1/fiscal-events/<str:id>/refresh", RefreshEvent.as_view()),
    path("v1/fiscal-events/<str:id>/pdf", event_file_view("pdf").as_view()),
    path("v1/fiscal-events/<str:id>/xml", event_file_view("xml").as_view()),
]
