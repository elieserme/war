"""The jobs of the sales"""

from celery import shared_task
from django.db import transaction
from django.utils import timezone

from core.events import touch
from core.text import sao_paulo_today
from sales.models import SalesOrder


@shared_task
def expire_quotes() -> int:
    """The quotes past their validity become expired (docs/04 §11.3), every hour, for every
    company, as the day ends in São Paulo. A direct update: it makes no revision, as a job of the
    system. A queryset update skips the signals: the event streams are told here."""
    quotes = SalesOrder.objects.filter(status="quote", valid_until__lt=sao_paulo_today())
    with transaction.atomic():
        companies = set(quotes.values_list("tenant_id", flat=True))
        expired = quotes.update(status="expired", updated_at=timezone.now())
        for company in companies:
            touch(company, "sales_order")
    return expired
