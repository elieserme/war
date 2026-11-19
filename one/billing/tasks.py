"""The job of the invoices"""

from celery import shared_task


@shared_task
def run_billing() -> list[int]:
    """Every hour: the invoices of the next month, the periods, the statuses and the reminders"""
    from billing.service import run

    return list(run())
