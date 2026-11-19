"""The tasks of the API (Celery on Redis; the schedule is django-celery-beat's)"""

import logging

from celery import shared_task
from django.conf import settings
from django.core.mail import EmailMultiAlternatives

from core.mail import render

log = logging.getLogger("decisao")


@shared_task(autoretry_for=(OSError,), retry_backoff=30, retry_backoff_max=3600, max_retries=8)
def send_mail(to: str, template: str, payload: dict) -> None:
    subject, text, html = render(template, payload)
    message = EmailMultiAlternatives(
        subject, text, settings.DEFAULT_FROM_EMAIL, [to], headers={"X-Decisao-Template": template}
    )
    message.attach_alternative(html, "text/html")
    message.send()
    if settings.MAIL_MOCK:
        log.info("E-mail (mock) to=%s subject=%s", to, subject)
