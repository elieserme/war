"""The jobs of the sales"""

from celery import shared_task
from django.utils import timezone

from core.text import sao_paulo_today
from sales.models import SalesOrder


@shared_task
def expire_quotes() -> int:
    """The quotes past their validity become expired (docs/04 §11.3), every hour, for every
    company, as the day ends in São Paulo. A direct update: it makes no revision, as a job of the
    system."""
    quotes = SalesOrder.objects.filter(status="quote", valid_until__lt=sao_paulo_today())
    return quotes.update(status="expired", updated_at=timezone.now())
