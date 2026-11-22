"""The e-mails, ported from the Go API's mail_test.go: Django has no outbox table; each e-mail is a
Celery task (core.tasks.send_mail) that the broker keeps and retries when the SMTP fails"""

from celery.exceptions import Retry
from django.core import mail
from django.core.mail import EmailMultiAlternatives

from core.tasks import send_mail


def test_the_welcome_is_sent_with_its_html(api):
    owner = api.signup("Loja A")
    sent = [m for m in mail.outbox if m.to == [owner.email]]
    assert len(sent) == 1
    assert sent[0].extra_headers["X-Decisao-Template"] == "welcome"
    html = next(content for content, kind in sent[0].alternatives if kind == "text/html")
    assert "Loja A" in html


def test_a_failure_of_the_smtp_is_retried(monkeypatch):
    """Eager tasks re-raise instead of retrying: the retry the worker would schedule is caught"""
    retried = []

    def retry(exc=None, countdown=None, **kwargs):
        retried.append((exc, countdown))
        raise Retry(exc=exc, when=countdown)

    def down(self, fail_silently=False):
        raise ConnectionRefusedError("the SMTP is down")

    monkeypatch.setattr(EmailMultiAlternatives, "send", down)
    monkeypatch.setattr(send_mail, "retry", retry)
    assert OSError in send_mail.autoretry_for
    assert send_mail.max_retries == 8
    result = send_mail.apply(args=("x@e2e.test", "welcome", {"name": "X", "company": "Loja A", "link": "/"}))
    assert result.state == "RETRY"
    ((error, countdown),) = retried
    assert isinstance(error, ConnectionRefusedError)
    assert countdown is not None and countdown > 0


# The payloads of every template, as the API enqueues them (the same as api/internal/core/mail_test.go)
SUBSCRIPTION = "https://app.taligent.com.br/settings/subscription"
INVOICE = {"name": "Ana", "company": "Loja A", "number": "2026-000123", "total": "R$ 89,90", "link": SUBSCRIPTION}
TICKET = {
    "number": "42",
    "company": "Loja A",
    "subject": "Erro ao imprimir",
    "category": "Problema",
    "excerpt": "A impressão sai em branco.\nSegue a tela.",
    "link": "https://app.taligent.com.br/support/x",
}
SAMPLES = {
    "welcome": {"name": "Ana", "company": "Loja A", "link": "https://app.taligent.com.br/"},
    "invite": {"name": "", "company": "Loja A", "hours": "72", "link": "https://app.taligent.com.br/auth/invite?t=x"},
    "reset_password": {"name": "Ana", "minutes": "30", "link": "https://app.taligent.com.br/auth/change-password?t=x"},
    "company_inactive": {
        "name": "Ana",
        "company": "Loja A",
        "days": "14",
        "inactiveDays": "76",
        "deleteOn": "03/12/2026",
        "link": "https://app.taligent.com.br/",
    },
    "invoice_created": INVOICE | {"plan": "Essencial", "period": "dezembro de 2026", "dueOn": "10/12/2026"},
    "invoice_due_soon": INVOICE | {"dueOn": "10/12/2026"},
    "invoice_overdue": INVOICE | {"dueOn": "10/12/2026", "readOnlyOn": "17/12/2026"},
    "subscription_read_only": INVOICE,
    "invoice_paid": INVOICE,
    "support_opened": TICKET | {"author": "Bruno", "link": "https://admin.taligent.com.br/support/x"},
    "support_user_reply": TICKET | {"author": "Bruno", "link": "https://admin.taligent.com.br/support/x"},
    "support_reply": TICKET | {"name": "Bruno"},
    "support_created": TICKET | {"name": "Bruno"},
    "support_closed": TICKET | {"name": "Bruno", "excerpt": ""},
    "mfa_enabled": {"name": "Bruno", "link": "https://app.taligent.com.br/account/security"},
    "mfa_disabled": {
        "name": "Bruno",
        "by": "Ana, proprietária de Loja A",
        "link": "https://app.taligent.com.br/account/security",
    },
    "mfa_recovery_used": {"name": "Bruno", "left": "9", "link": "https://app.taligent.com.br/account/security"},
    "certificate_expiring": {
        "name": "Ana",
        "company": "Loja A",
        "days": "7",
        "validUntil": "29/11/2026",
        "link": "https://app.taligent.com.br/settings/fiscal",
    },
    "certificate_expired": {
        "name": "Ana",
        "company": "Loja A",
        "days": "0",
        "validUntil": "22/11/2026",
        "link": "https://app.taligent.com.br/settings/fiscal",
    },
}


def test_every_email_has_its_html_and_text(settings, tmp_path):
    from core.mail import render

    for name, payload in SAMPLES.items():
        subject, text, html = render(name, payload)
        for want in ("<!DOCTYPE html>", settings.MAIL_BRAND_NAME, payload["link"], f">{subject}<"):
            assert want in html, (name, want)
        assert payload["link"] in text and "<" not in text, (name, text)
        if name.startswith("invoice"):
            assert "R$ 89,90" in html, name


def test_the_email_escapes_the_payload():
    from core.mail import render

    _, _, html = render("welcome", {"name": "<b>Ana</b>", "company": '"Loja" & <i>', "link": "javascript:alert(1)"})
    for bad in ("<b>Ana", "<i>", 'href="javascript:'):
        assert bad not in html, bad
    assert "&lt;b&gt;Ana&lt;/b&gt;" in html


def test_an_email_without_a_value_leaves_its_row_out():
    import pytest

    from core.mail import render

    _, _, html = render("invoice_created", {"company": "Loja A", "number": "1", "total": "R$ 1,00"})
    assert ">Plano<" not in html and ">Vencimento<" not in html and ">Valor<" in html
    with pytest.raises(ValueError):
        render("nope", {})


def test_the_brand_comes_from_the_settings(settings):
    from core.mail import render

    settings.MAIL_BRAND_NAME, settings.MAIL_BRAND_COLOR = "Marca X", "#0a7c55"
    _, text, html = render("welcome", SAMPLES["welcome"])
    assert ">Marca X<" in html and "#0a7c55" in html and "Marca X" in text
