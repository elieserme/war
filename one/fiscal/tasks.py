"""The job of the certificates"""

from celery import shared_task


@shared_task
def warn_certificates() -> int:
    """Every hour: the e-mails of the certificates A1 about to expire or expired (docs/11 §3)"""
    from fiscal.views import run

    return run()
