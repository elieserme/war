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


@shared_task
def push_devices(tenant: str) -> int:
    """The silent push to the phones of the company (core/push.py); a failure is logged: the devices
    were stamped, the next change after EVERY pushes them again"""
    from core import push

    try:
        return push.push(tenant)
    except Exception as error:  # noqa: BLE001
        log.warning("Push: tenant=%s: %s", tenant, error)
        return 0
