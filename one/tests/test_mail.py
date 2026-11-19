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
