"""The jobs of the fiscal emission"""

from celery import shared_task


@shared_task
def warn_certificates() -> int:
    """Every hour: the e-mails of the certificates A1 about to expire or expired (docs/11 §3)"""
    from fiscal.views import run

    return run()


@shared_task
def poll_documents() -> int:
    """Every 30 s: the fiscal documents waiting for the SEFAZ or the prefecture (docs/11 §4)"""
    from fiscal.documents import poll

    return poll()
