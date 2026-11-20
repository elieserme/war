"""
The support tickets (docs/04 §15), ported from the Go API's tickets_test.go: a user opens one and
the support answers it in the admin; the operator opens one for a user, answers and closes it; a
reply of the company reopens a ticket closed for up to 7 days.
"""

from datetime import timedelta

import pytest
from django.core import mail

from billing.models import Subscription
from core.audit import now
from operators.models import PlatformAudit
from support.models import SupportTicket
from tests.conftest import cnpj, mails, operator, png_image, uuid_v7

SUPPORT_EMAIL = "suporte@e2e.test"
PDF = b"%PDF-1.4\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n"


@pytest.fixture(autouse=True)
def _support_email(settings):
    settings.SUPPORT_EMAIL = SUPPORT_EMAIL


def ticket_form(fields: dict, *files: tuple[str, str, bytes]) -> tuple[bytes, str]:
    """A multipart body with the text fields and the files (name, content type, bytes) in "files" """
    boundary = "decisao-support-boundary"
    body = b""
    for key, value in fields.items():
        body += f'--{boundary}\r\nContent-Disposition: form-data; name="{key}"\r\n\r\n{value}\r\n'.encode()
    for name, kind, data in files:
        body += (
            (
                f'--{boundary}\r\nContent-Disposition: form-data; name="files"; filename="{name}"\r\n'
                f"Content-Type: {kind}\r\n\r\n"
            ).encode()
            + data
            + b"\r\n"
        )
    body += f"--{boundary}--\r\n".encode()
    return body, f"multipart/form-data; boundary={boundary}"


def post_form(api, path: str, session, fields: dict, *files):
    body, kind = ticket_form(fields, *files)
    return api.send("POST", path, data=body, content_type=kind, token=session.access)


def test_a_user_opens_a_ticket_and_the_support_answers_it(api):
    owner = api.signup("Loja Suporte")
    seller = api.member(owner, "seller")
    other = api.member(owner, "seller")
    admin = api.member(owner, "admin")

    opened = post_form(
        api,
        "/v1/support/tickets",
        seller,
        {
            "subject": "Erro ao salvar o orçamento",
            "category": "problem",
            "body": "Aparece um erro.\nJá tentei duas vezes.",
        },
        ("tela 1.png", "image/png", png_image()),
        ("C:\\docs\\nota.pdf", "application/pdf", PDF),
    ).expect(201)
    id_ = opened["id"]
    assert opened["status"] == "waiting_support"
    assert opened["openedBy"] == "user"
    assert opened["user"]["email"] == seller.email
    message = opened["messages"][0]
    assert message["body"] == "Aparece um erro.\nJá tentei duas vezes."
    assert message["authorName"] == "Membro seller"
    files = message["attachments"]
    assert [(f["fileName"], f["contentType"]) for f in files] == [
        ("tela 1.png", "image/png"),
        ("nota.pdf", "application/pdf"),
    ]
    assert f"{owner.company_id}/support/{id_}/" in files[1]["url"]
    assert mails(SUPPORT_EMAIL, "support_opened") == 1

    # Who sees it: the user, and support.manage (the owner and the admin); not another seller
    assert len(api.get("/v1/support/tickets", seller).expect(200)) == 1
    assert len(api.get("/v1/support/tickets", other).expect(200)) == 0
    api.get(f"/v1/support/tickets/{id_}", other).problem(404, "not_found")
    api.post(f"/v1/support/tickets/{id_}/messages", {"body": "Eu também"}, other).problem(404, "not_found")
    assert len(api.get("/v1/support/tickets?status=open", admin).expect(200)) == 1
    assert len(api.get("/v1/support/tickets?mine=true", admin).expect(200)) == 0
    assert api.get(f"/v1/support/tickets/{id_}", owner).expect(200)["subject"] == "Erro ao salvar o orçamento"
    # Not from another company
    stranger = api.signup("Outra Loja")
    api.get(f"/v1/support/tickets/{id_}", stranger).problem(404, "not_found")

    # The support answers: the ticket waits for the user, who hears of it
    op, _ = operator(api)
    api.get("/v1/platform/support/tickets", owner).problem(401, "token_invalid")
    found = api.get(f"/v1/platform/support/tickets?status=waiting_support&q={opened['number']}", op).expect(200)
    assert len(found) == 1
    assert found[0]["companyName"] == "Loja Suporte"
    answered = api.post(
        f"/v1/platform/support/tickets/{id_}/messages", {"body": "Corrigimos; pode tentar de novo?"}, op
    ).expect(201)
    assert answered["status"] == "waiting_user"
    assert answered["lastAuthor"] == "operator"
    assert answered["messages"][1]["author"] == "operator"
    assert mails(seller.email, "support_reply") == 1

    # The user answers back
    again = post_form(
        api,
        f"/v1/support/tickets/{id_}/messages",
        seller,
        {"body": "Funcionou, obrigado!"},
        ("ok.png", "image/png", png_image()),
    ).expect(201)
    assert again["status"] == "waiting_support"
    assert len(again["messages"][2]["attachments"]) == 1
    assert mails(SUPPORT_EMAIL, "support_user_reply") == 1

    # Closed: the user hears of it, and may reopen it by replying within 7 days
    closed = api.action(f"/v1/platform/support/tickets/{id_}/close", op).expect(200)
    assert closed["status"] == "closed"
    assert closed["reopenUntil"] is not None
    assert mails(seller.email, "support_closed") == 1
    api.action(f"/v1/platform/support/tickets/{id_}/close", op).problem(409, "ticket_closed")
    reopened = api.post(f"/v1/support/tickets/{id_}/messages", {"body": "Voltou a acontecer."}, seller).expect(201)
    assert reopened["status"] == "waiting_support"
    assert reopened["closedAt"] is None
    # After 7 days, a reply is a new ticket
    api.action(f"/v1/platform/support/tickets/{id_}/close", op).expect(200)
    SupportTicket.objects.filter(id=id_).update(closed_at=now() - timedelta(days=8))
    api.post(f"/v1/support/tickets/{id_}/messages", {"body": "E agora?"}, seller).problem(409, "ticket_closed")
    # The support may always reopen it
    reply = api.post(f"/v1/platform/support/tickets/{id_}/messages", {"body": "Reabrimos."}, op).expect(201)
    assert reply["status"] == "waiting_user"

    actions = list(
        PlatformAudit.objects.filter(target_type="support_ticket", target_id=id_)
        .order_by("created_at")
        .values_list("action", flat=True)
    )
    # The close refused (409) audits nothing
    assert actions == [
        "support.ticket_replied",
        "support.ticket_closed",
        "support.ticket_closed",
        "support.ticket_replied",
    ]


def test_an_operator_opens_a_ticket_for_a_user(api, settings):
    settings.SUPPORT_EMAIL = ""
    owner = api.signup("Loja Contato")
    stranger = api.signup("Loja Alheia")
    op, _ = operator(api)
    body = {
        "companyId": owner.company_id.lower(),
        "userId": owner.user_id,
        "subject": "Confirme o endereço",
        "category": "question",
        "body": "Precisamos confirmar o endereço da empresa.",
    }
    opened = api.post("/v1/platform/support/tickets", body, op).expect(201)
    id_ = opened["id"]
    assert opened["status"] == "waiting_user"
    assert opened["openedBy"] == "operator"
    assert opened["companyId"] == owner.company_id
    assert mails(owner.email, "support_created") == 1
    assert api.get(f"/v1/support/tickets/{id_}", owner).expect(200)["messages"][0]["author"] == "operator"
    assert len(api.get(f"/v1/platform/support/tickets?companyId={owner.company_id}", op).expect(200)) == 1
    assert len(api.get("/v1/platform/support/tickets?category=billing", op).expect(200)) == 0
    # Without SUPPORT_EMAIL, the reply of the user e-mails nobody
    api.post(f"/v1/support/tickets/{id_}/messages", {"body": "Está certo."}, owner).expect(201)
    assert not [m for m in mail.outbox if m.extra_headers.get("X-Decisao-Template") == "support_user_reply"]

    # The user must be of the company
    api.post("/v1/platform/support/tickets", {**body, "userId": stranger.user_id}, op).invalid("userId")
    api.post("/v1/platform/support/tickets", {**body, "companyId": cnpj()}, op).invalid("companyId")
    api.post("/v1/platform/support/tickets", {**body, "userId": None}, op).invalid("userId")
    # Only operators
    api.post("/v1/platform/support/tickets", body, owner).problem(401, "token_invalid")
    api.get(f"/v1/platform/support/tickets/{uuid_v7()}", op).problem(404, "not_found")
    assert PlatformAudit.objects.filter(action="support.ticket_opened", target_id=id_).count() == 1


def test_a_ticket_is_checked(api):
    owner = api.signup("Loja Regras")
    ok = {"subject": "Dúvida", "category": "question", "body": "Como emito um orçamento?"}
    api.post("/v1/support/tickets", {**ok, "subject": " "}, owner).invalid("subject")
    api.post("/v1/support/tickets", {**ok, "subject": "a" * 201}, owner).invalid("subject")
    api.post("/v1/support/tickets", {**ok, "category": "urgent"}, owner).invalid("category")
    api.post("/v1/support/tickets", {**ok, "body": ""}, owner).invalid("body")
    fields = {"subject": "S", "category": "problem", "body": "B"}
    six = [(f"{i}.png", "image/png", png_image()) for i in range(6)]
    post_form(api, "/v1/support/tickets", owner, fields, *six).invalid("files")
    post_form(api, "/v1/support/tickets", owner, fields, ("script.sh", "image/png", b"#!/bin/sh\necho oi\n")).problem(
        415, "unsupported_media_type"
    )
    post_form(api, "/v1/support/tickets", owner, fields, ("vazio.pdf", "application/pdf", b"")).invalid("files[0]")
    # 10 MB in all, under the limit of the body
    half = b"%PDF-1.4\n" + bytes(5_300_000)
    post_form(
        api,
        "/v1/support/tickets",
        owner,
        fields,
        ("a.pdf", "application/pdf", half),
        ("b.pdf", "application/pdf", half),
    ).invalid("files")
    assert not SupportTicket.objects.filter(company_id=owner.company_id).exists()

    # A read-only company (unpaid) may still ask for help
    row = Subscription.objects.get(company_id=owner.company_id)
    row.status = "read_only"
    with api.capture(execute=True):
        row.save(update_fields=["status"])
    api.post("/v1/colors", {"name": "Verde"}, owner).problem(402, "subscription_read_only")
    id_ = api.post("/v1/support/tickets", {**ok, "category": "billing"}, owner).expect(201)["id"]
    api.post(f"/v1/support/tickets/{id_}/messages", {"body": "Já paguei."}, owner).expect(201)

    # A suspended member opens none
    row.status = "active"
    with api.capture(execute=True):
        row.save(update_fields=["status"])
    seller = api.member(owner, "seller")
    api.put(
        "/v1/users/" + api.member_id(owner, seller.email),
        {"roleIds": [api.role_id(owner, "seller")], "status": "suspended"},
        owner,
    ).expect(200)
    api.post("/v1/support/tickets", ok, seller).problem(403, "membership_inactive")


def test_the_admin_role_of_an_older_company_gets_support_manage(api):
    """The migration's grant: an admin role without it (a company made before) gets it"""
    import importlib

    from django.apps import apps
    from django.contrib.auth.models import Permission

    from accounts.models import Role

    owner = api.signup("Loja Antiga")
    admin = Role.objects.get(tenant_id=owner.company_id, code="admin")
    manage = Permission.objects.get(codename="support.manage")
    admin.group.permissions.remove(manage)
    importlib.import_module("accounts.migrations.0005_support_manage").grant(apps, None)
    assert admin.group.permissions.filter(codename="support.manage").exists()
