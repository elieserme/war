"""
The support tickets (docs/04 §15), the contract of the Go API (api/internal/support): a user of a
company opens one and answers it; the support team (the operators of the platform) answers,
opens one for a user and closes them. A ticket belongs to its company and to a user of it, who
sees it with the users of support.manage (admin and owner).

    waiting_support ──(the support replies)──▶ waiting_user ──(the company replies)──▶ waiting_support
            any ──(an operator closes)──▶ closed ──(a reply within 7 days, or the support's)──▶ reopened

A message takes up to 5 files (images or PDF, 10 MB in all), in S3 under
{company}/support/{ticket}/ and read by presigned links. The routes of the company write even when
it is read only (core.access): an unpaid company may still ask for help. The support team hears
of a ticket opened or answered by e-mail (SUPPORT_EMAIL); the user, of an answer, of a ticket
opened for them and of its close. Every change of an operator is audited.
"""

from __future__ import annotations

import json
import logging
import re
from datetime import timedelta
from pathlib import Path
from uuid import UUID

from django.conf import settings
from django.core.files.storage import default_storage
from django.db import transaction
from django.db.models import Count, OuterRef, Q, Subquery
from django.urls import path

from accounts.models import Company, Membership, User
from billing.models import Counter
from core import access, images, mail, problems
from core.audit import now
from core.http import body_of, created, flag, ok, origin_of, page_response, paging, required, text_of, text_param
from core.ids import new_id, parse_uuid, path_id
from core.json import instant
from core.openapi import SCHEMAS
from core.resources import View
from core.spec import NOT_BLANK, Errors, check, max_len
from operators.auth import audit, operator
from support.models import SupportAttachment, SupportMessage, SupportTicket

log = logging.getLogger("decisao")

# The schemas of the Go API's document (api/internal/docs/custom.json), the same contract
SCHEMAS.update(json.loads((Path(__file__).parent / "schemas.json").read_text(encoding="utf-8")))

MANAGE = "support.manage"
REOPEN_DAYS = 7
MAX_SUBJECT = 200
MAX_BODY = 10_000
EXCERPT = 600
# A message takes up to 5 files of 10 MB in all: under MAX_BODY_BYTES (11 MB) with the envelope
MAX_FILES = 5
MAX_FILES_BYTES = 10 * 1024 * 1024
CATEGORIES = {"question": "Dúvida", "problem": "Problema", "billing": "Cobrança", "suggestion": "Sugestão"}
COMPANY_TICKETS = "/v1/support/tickets/"
PLATFORM_TICKETS = "/v1/platform/support/tickets/"
UNSAFE = re.compile(r"[^A-Za-z0-9._-]+")


# ---- the tickets


def tickets():
    last = SupportMessage.objects.filter(ticket=OuterRef("pk")).order_by("-created_at", "-id").values("author")[:1]
    return SupportTicket.objects.select_related("company", "user").annotate(
        message_count=Count("messages"), last_author=Subquery(last)
    )


def load(id_: UUID, company: str = "") -> SupportTicket | None:
    query = tickets().filter(id=id_)
    if company:
        query = query.filter(company_id=company)
    return query.first()


def lock(id_: UUID, company: str = "") -> SupportTicket:
    """Holds the ticket for a change, in the transaction (404 when there is none)"""
    query = SupportTicket.objects.select_for_update().filter(id=id_)
    if company:
        query = query.filter(company_id=company)
    if not list(query.values_list("id", flat=True)):
        raise problems.not_found()
    return load(id_, company)


def reopen_until(t: SupportTicket):
    """Until when a reply of the company reopens the closed ticket"""
    return t.closed_at + timedelta(days=REOPEN_DAYS) if t.closed_at else None


def view(t: SupportTicket) -> dict:
    user = t.user
    until = reopen_until(t)
    return {
        "id": str(t.id),
        "number": t.number,
        "companyId": t.company_id,
        "companyName": t.company.trade_name,
        "user": {"id": str(user.id), "name": user.name, "email": user.email} if user else None,
        "subject": t.subject,
        "category": t.category,
        "status": t.status,
        "openedBy": t.opened_by,
        "lastMessageAt": instant(t.last_message_at),
        "lastAuthor": t.last_author,
        "messageCount": t.message_count,
        "createdAt": instant(t.created_at),
        "closedAt": instant(t.closed_at) if t.closed_at else None,
        "reopenUntil": instant(until) if until else None,
    }


def detail(t: SupportTicket) -> dict:
    """The ticket with its messages, the oldest first, and their files"""
    messages = list(SupportMessage.objects.filter(ticket=t).order_by("created_at", "id"))
    files: dict[UUID, list[dict]] = {}
    for a in SupportAttachment.objects.filter(message__ticket=t).order_by("created_at", "id"):
        files.setdefault(a.message_id, []).append(
            {
                "id": str(a.id),
                "fileName": a.file_name,
                "contentType": a.content_type,
                "size": a.size_bytes,
                "url": images.presigned(a.storage_key),
            }
        )
    out = view(t)
    out["messages"] = [
        {
            "id": str(m.id),
            "author": m.author,
            "authorName": m.author_name,
            "body": m.body,
            "createdAt": instant(m.created_at),
            "attachments": files.get(m.id, []),
        }
        for m in messages
    ]
    return out


def answer(id_: UUID, location: str = ""):
    """The ticket as stored now, after its transaction: 201 at location, else 200"""
    t = load(id_)
    if t is None:
        raise problems.not_found()
    if location:
        return created(detail(t), location + str(id_))
    return ok(detail(t))


def next_number() -> int:
    counter, _ = Counter.objects.select_for_update().get_or_create(name="support_ticket")
    counter.value += 1
    counter.save(update_fields=["value"])
    return counter.value


# ---- a message: what opens a ticket or answers it


class Message:
    def __init__(self):
        self.company_id = ""
        self.user_id: UUID | None = None
        self.subject = ""
        self.category = ""
        self.body = ""
        self.files: list[tuple[str, bytes]] = []

    def check(self, opening: bool) -> None:
        e = Errors()
        if opening:
            check(e, "subject", self.subject, [NOT_BLANK, max_len(MAX_SUBJECT)])
            if self.category not in CATEGORIES:
                e.add("category", "deve ser question, problem, billing ou suggestion")
        check(e, "body", self.body, [NOT_BLANK, max_len(MAX_BODY)])
        if len(self.files) > MAX_FILES:
            e.add("files", f"envie no máximo {MAX_FILES} arquivos")
        e.check()


def read_message(request) -> Message:
    """A message as JSON, or as multipart/form-data with its files in the part "files" (one part
    per file) and the other fields as text parts"""
    m = Message()
    if not (request.content_type or "").startswith("multipart/form-data"):
        body = required(body_of(request))
        m.company_id = (text_of(body, "companyId") or "").strip().upper()
        raw = body.get("userId")
        if raw is not None:
            m.user_id = parse_uuid(raw)
            if m.user_id is None:
                raise problems.bad_request("JSON inválido: o valor de 'userId' deve ser um UUID.")
        m.subject = text_of(body, "subject") or ""
        m.category = text_of(body, "category") or ""
        m.body = text_of(body, "body") or ""
        return m
    from rest_framework.exceptions import ParseError

    try:
        data, files = request.data, request.FILES
    except ParseError as error:
        raise problems.bad_request(str(error.detail)) from None
    for part in [*files.getlist("files"), *files.getlist("file")]:
        m.files.append((part.name or "", part.read()))

    def field(name: str) -> str:
        value = data.get(name)
        return value if isinstance(value, str) else ""

    m.company_id = field("companyId").strip().upper()
    user = field("userId").strip()
    if user:
        m.user_id = parse_uuid(user)
        if m.user_id is None:
            raise problems.invalid("userId", "deve ser um UUID")
    m.subject, m.category, m.body = field("subject"), field("category"), field("body")
    return m


def kind_of(data: bytes) -> str:
    """The kind of a file by its content (not by its name nor its header)"""
    if data.startswith(b"\xff\xd8\xff"):
        return "image/jpeg"
    if data.startswith(b"\x89PNG\r\n\x1a\n"):
        return "image/png"
    if data.startswith((b"GIF87a", b"GIF89a")):
        return "image/gif"
    if len(data) > 12 and data[:4] == b"RIFF" and data[8:12] == b"WEBP":
        return "image/webp"
    if data.startswith(b"%PDF-"):
        return "application/pdf"
    return ""


def check_files(files: list[tuple[str, bytes]]) -> list[str]:
    """422 for an empty file or files above 10 MB in all, 415 for one that is not an image or a
    PDF; their content types"""
    if sum(len(data) for _, data in files) > MAX_FILES_BYTES:
        raise problems.invalid("files", "os arquivos devem somar até 10 MB")
    kinds = []
    for i, (_, data) in enumerate(files):
        if not data:
            raise problems.invalid(f"files[{i}]", "arquivo vazio")
        kind = kind_of(data)
        if not kind:
            raise problems.Problem(
                415,
                "unsupported_media_type",
                "Tipo de arquivo não suportado",
                "Envie imagens (JPEG, PNG, GIF ou WebP) ou PDF.",
            )
        kinds.append(kind)
    return kinds


def file_name(sent: str) -> tuple[str, str]:
    """The name shown (the base of what was sent, up to 255 characters) and the one of the key
    (only safe characters, up to 80)"""
    name = sent.replace("\\", "/").rsplit("/", 1)[-1].strip()
    if name in ("", "."):
        name = "arquivo"
    name = name[:255]
    safe = UNSAFE.sub("-", name).strip("-.") or "arquivo"
    return name, safe[-80:]


class Stored:
    def __init__(self, id_: UUID, name: str, content_type: str, key: str, size: int):
        self.id, self.name, self.content_type, self.key, self.size = id_, name, content_type, key, size


def store(company: str, ticket_id: UUID, files: list[tuple[str, bytes]]):
    """Writes the files to S3 under {company}/support/{ticket}/ (deleted with the company); the
    function it answers deletes them again when the transaction that refers to them fails"""
    kinds = check_files(files)
    written: list[Stored] = []

    def remove():
        for f in written:
            try:
                default_storage.delete(f.key)
            except Exception:
                log.warning("A file of a support ticket was not deleted key=%s", f.key, exc_info=True)

    for (sent, data), kind in zip(files, kinds, strict=True):
        id_ = new_id()
        name, safe = file_name(sent)
        key = f"{company}/support/{ticket_id}/{id_}/{safe}"
        try:
            images.put(key, data, kind)
        except Exception:
            log.warning("A file of a support ticket was not stored key=%s", key, exc_info=True)
            remove()
            raise problems.Problem(
                503,
                "storage_unavailable",
                "Armazenamento indisponível",
                "Não foi possível guardar os arquivos. Tente de novo.",
            ) from None
        written.append(Stored(id_, name, kind, key, len(data)))
    return written, remove


def insert_message(ticket_id, author: str, user_id, account_id, author_name: str, body: str, files, moment):
    """The message and its files (already stored)"""
    m = SupportMessage.objects.create(
        id=new_id(),
        ticket_id=ticket_id,
        author=author,
        user_id=user_id,
        account_id=account_id,
        author_name=author_name,
        body=body.strip(),
        created_at=moment,
    )
    SupportAttachment.objects.bulk_create(
        SupportAttachment(
            id=f.id,
            message=m,
            file_name=f.name,
            content_type=f.content_type,
            size_bytes=f.size,
            storage_key=f.key,
            created_at=moment,
        )
        for f in files
    )


# ---- the e-mails


def payload(t: SupportTicket, body: str, link: str) -> dict:
    excerpt = body.strip()
    if len(excerpt) > EXCERPT:
        excerpt = excerpt[:EXCERPT] + "…"
    return {
        "number": str(t.number),
        "company": t.company.trade_name,
        "subject": t.subject,
        "category": CATEGORIES.get(t.category, t.category),
        "excerpt": excerpt,
        "link": link,
    }


def to_user(t: SupportTicket, template: str, body: str) -> None:
    """E-mails the user of the ticket, when it still has one"""
    if t.user is None:
        return
    p = payload(t, body, f"{settings.WEB_URL}/support/{t.id}")
    p["name"] = t.user.name
    mail.enqueue(t.user.email, template, p)


def to_team(t: SupportTicket, template: str, author: str, body: str) -> None:
    """E-mails the support team (SUPPORT_EMAIL), when there is one"""
    if not settings.SUPPORT_EMAIL:
        return
    p = payload(t, body, f"{settings.ADMIN_URL}/support/{t.id}")
    p["author"] = author
    mail.enqueue(settings.SUPPORT_EMAIL, template, p)


# ---- the lists


def filtered(origin, query):
    """?status=: one status, or open (any but closed)"""
    status = origin.param("status") or ""
    if status == "open":
        return query.exclude(status="closed")
    if status:
        return query.filter(status=status)
    return query


def by_number(q: str) -> Q:
    return Q(number=int(q)) if q.isdigit() and len(q) < 19 else Q(pk__in=[])


def page_of(request, origin, query):
    page, size = paging(origin)
    total = query.count()
    rows = query.order_by("-last_message_at", "-number")[page * size : page * size + size]
    return page_response(origin, [view(t) for t in rows], page, size, total)


# ---- the company (/v1/support)


def member(request):
    """The caller with an active membership"""
    caller = access.authenticate(request)
    company = caller.company()
    if not caller.access.active:
        raise problems.forbidden(access.INACTIVE, "O acesso a esta empresa está suspenso.")
    return caller, company


def visible(caller, t: SupportTicket) -> bool:
    """Its own ticket, or any with support.manage"""
    return caller.can(MANAGE) or (t.user_id is not None and str(t.user_id) == str(caller.user_id))


def user_name(user_id) -> str:
    return User.objects.filter(id=user_id).values_list("name", flat=True).first() or ""


class Tickets(View):
    """
    GET: the tickets of the caller, or every ticket of the company with support.manage (mine=true
    keeps the caller's own), the latest activity first. POST: opens a ticket (subject, category,
    body and up to 5 files, images or PDF of 10 MB in all), waiting for the support, who hears of
    it by e-mail (SUPPORT_EMAIL). Writes even when the company is read only.
    """

    openapi_request, openapi_form = "SupportTicketInput", "SupportTicketInputForm"
    openapi_response = {"GET": "[SupportTicket]", "POST": "SupportTicketDetail"}
    openapi_created = True
    openapi_query = [
        ("status", "waiting_support, waiting_user, closed, ou open (todos menos closed)"),
        ("q", "O assunto ou o número"),
        ("mine", "true: só os do usuário (para quem tem support.manage)"),
    ]

    def get(self, request):
        caller, company = member(request)
        origin = origin_of(request)
        query = filtered(origin, tickets().filter(company_id=company))
        if not caller.can(MANAGE) or flag(origin, "mine"):
            query = query.filter(user_id=caller.user_id)
        q = text_param(origin, "q").strip()
        if q:
            query = query.filter(Q(subject__icontains=q) | by_number(q))
        return page_of(request, origin, query)

    def post(self, request):
        caller, company = member(request)
        m = read_message(request)
        m.check(True)
        id_ = new_id()
        files, remove = store(company, id_, m.files)
        try:
            with transaction.atomic():
                moment = now()
                name = user_name(caller.user_id)
                SupportTicket.objects.create(
                    id=id_,
                    number=next_number(),
                    company_id=company,
                    user_id=caller.user_id,
                    subject=m.subject.strip(),
                    category=m.category,
                    status="waiting_support",
                    opened_by="user",
                    last_message_at=moment,
                    created_at=moment,
                )
                insert_message(id_, "user", caller.user_id, None, name, m.body, files, moment)
                to_team(load(id_), "support_opened", name, m.body)
        except Exception:
            remove()
            raise
        return answer(id_, COMPANY_TICKETS)


class Ticket(View):
    """The ticket with its messages and their files (presigned links); 404 for one the caller does
    not see"""

    openapi_response = "SupportTicketDetail"

    def get(self, request, id):
        caller, company = member(request)
        t = load(path_id(id), company)
        if t is None or not visible(caller, t):
            raise problems.not_found()
        return ok(detail(t))


class Messages(View):
    """
    Answers the ticket (body and up to 5 files): it waits for the support again, who hears of it
    by e-mail. A closed ticket reopens within 7 days of its close; after that, 409 ticket_closed
    (a new ticket).
    """

    openapi_request, openapi_form = "SupportMessageInput", "SupportMessageInputForm"
    openapi_response, openapi_created = "SupportTicketDetail", True

    def post(self, request, id):
        caller, company = member(request)
        id_ = path_id(id)
        m = read_message(request)
        m.check(False)
        files, remove = store(company, id_, m.files)
        try:
            with transaction.atomic():
                moment = now()
                t = lock(id_, company)
                if not visible(caller, t):
                    raise problems.not_found()
                if t.status == "closed" and moment > reopen_until(t):
                    raise problems.conflict(
                        "ticket_closed", "O chamado foi encerrado há mais de 7 dias. Abra um novo chamado."
                    )
                name = user_name(caller.user_id)
                SupportTicket.objects.filter(id=id_).update(
                    status="waiting_support",
                    closed_at=None,
                    closed_by=None,
                    last_message_at=moment,
                    updated_at=moment,
                )
                insert_message(id_, "user", caller.user_id, None, name, m.body, files, moment)
                to_team(t, "support_user_reply", name, m.body)
        except Exception:
            remove()
            raise
        return answer(id_, COMPANY_TICKETS)


# ---- the platform (/v1/platform/support)


class PlatformTickets(View):
    """
    GET: the tickets of every company, the latest activity first; q is the subject, the name or the
    CNPJ of the company, or the number. POST: opens a ticket for a user of a company (companyId,
    userId, subject, category, body and files), waiting for the user, who hears of it by e-mail.
    """

    openapi_request, openapi_form = "PlatformSupportTicketInput", "PlatformSupportTicketInputForm"
    openapi_response = {"GET": "[SupportTicket]", "POST": "SupportTicketDetail"}
    openapi_created = True
    openapi_query = [
        ("status", "waiting_support, waiting_user, closed, ou open (todos menos closed)"),
        ("companyId", "O CNPJ da empresa"),
        ("category", "question, problem, billing ou suggestion"),
        ("q", "O assunto, o nome ou o CNPJ da empresa, ou o número"),
    ]

    def get(self, request):
        operator(request)
        origin = origin_of(request)
        query = filtered(origin, tickets())
        company = text_param(origin, "companyId").strip()
        if company:
            query = query.filter(company_id=company.upper())
        category = origin.param("category") or ""
        if category:
            query = query.filter(category=category)
        q = text_param(origin, "q").strip()
        if q:
            query = query.filter(
                Q(subject__icontains=q)
                | Q(company__trade_name__icontains=q)
                | Q(company__legal_name__icontains=q)
                | Q(company_id=q.upper())
                | by_number(q)
            )
        return page_of(request, origin, query)

    def post(self, request):
        caller = operator(request)
        m = read_message(request)
        m.check(True)
        e = Errors()
        if not m.company_id:
            e.add("companyId", "não deve ser nulo")
        if m.user_id is None:
            e.add("userId", "não deve ser nulo")
        e.check()
        if not Company.objects.filter(id=m.company_id).exists():
            raise problems.invalid("companyId", "empresa não encontrada")
        if not Membership.objects.filter(tenant_id=m.company_id, user_id=m.user_id).exists():
            raise problems.invalid("userId", "não é usuário da empresa")
        id_ = new_id()
        files, remove = store(m.company_id, id_, m.files)
        try:
            with transaction.atomic():
                moment = now()
                name = user_name(caller.account_id)
                number = next_number()
                SupportTicket.objects.create(
                    id=id_,
                    number=number,
                    company_id=m.company_id,
                    user_id=m.user_id,
                    subject=m.subject.strip(),
                    category=m.category,
                    status="waiting_user",
                    opened_by="operator",
                    account_id=caller.account_id,
                    last_message_at=moment,
                    created_at=moment,
                )
                insert_message(id_, "operator", None, caller.account_id, name, m.body, files, moment)
                to_user(load(id_), "support_created", m.body)
                audit(
                    caller,
                    "support.ticket_opened",
                    "support_ticket",
                    str(id_),
                    {"number": number, "company": m.company_id, "subject": m.subject.strip()},
                )
        except Exception:
            remove()
            raise
        return answer(id_, PLATFORM_TICKETS)


class PlatformTicket(View):
    """The ticket of any company with its messages and their files (presigned links)"""

    openapi_response = "SupportTicketDetail"

    def get(self, request, id):
        operator(request)
        return answer(path_id(id))


def change(request, caller, action: str, files, fn, location: str = ""):
    """fn(ticket, stored files, moment) on the ticket of the path, locked; audits the action and
    answers the ticket"""
    id_ = path_id(request.parser_context["kwargs"]["id"])
    t = load(id_)
    if t is None:
        raise problems.not_found()
    written, remove = store(t.company_id, id_, files)
    try:
        with transaction.atomic():
            moment = now()
            t = lock(id_)
            fn(t, written, moment)
            audit(caller, action, "support_ticket", str(id_), {"number": t.number, "company": t.company_id})
    except Exception:
        remove()
        raise
    return answer(id_, location)


class PlatformMessages(View):
    """Answers the ticket (body and up to 5 files): it waits for the user, reopened if it was
    closed, and the user hears of it by e-mail"""

    openapi_request, openapi_form = "SupportMessageInput", "SupportMessageInputForm"
    openapi_response, openapi_created = "SupportTicketDetail", True

    def post(self, request, id):
        caller = operator(request)
        m = read_message(request)
        m.check(False)

        def reply(t, files, moment):
            name = user_name(caller.account_id)
            SupportTicket.objects.filter(id=t.id).update(
                status="waiting_user", closed_at=None, closed_by=None, last_message_at=moment, updated_at=moment
            )
            insert_message(t.id, "operator", None, caller.account_id, name, m.body, files, moment)
            to_user(t, "support_reply", m.body)

        return change(request, caller, "support.ticket_replied", m.files, reply, PLATFORM_TICKETS)


class Close(View):
    """Closes the ticket: 409 ticket_closed when it is already; the user hears of it by e-mail and
    may reopen it within 7 days by replying"""

    openapi_response = "SupportTicketDetail"

    def post(self, request, id):
        caller = operator(request)

        def close(t, _files, moment):
            if t.status == "closed":
                raise problems.conflict("ticket_closed", "O chamado já está encerrado.")
            SupportTicket.objects.filter(id=t.id).update(
                status="closed", closed_at=moment, closed_by=caller.account_id, updated_at=moment
            )
            to_user(t, "support_closed", "")

        return change(request, caller, "support.ticket_closed", [], close)


urlpatterns = [
    path("v1/support/tickets", Tickets.as_view()),
    path("v1/support/tickets/<str:id>", Ticket.as_view()),
    path("v1/support/tickets/<str:id>/messages", Messages.as_view()),
    path("v1/platform/support/tickets", PlatformTickets.as_view()),
    path("v1/platform/support/tickets/<str:id>", PlatformTicket.as_view()),
    path("v1/platform/support/tickets/<str:id>/messages", PlatformMessages.as_view()),
    path("v1/platform/support/tickets/<str:id>/close", Close.as_view()),
]
