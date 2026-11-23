"""
The notas a month of the plan (docs/11 §11.3): what goes to the ACBr API in the name of the company
and spends its credit. The NF-e and NFS-e created in the calendar month of São Paulo, in any status
(a rejected one is spent too), and the events (CC-e and inutilizações, F11.8). The NFS-e of the
subscription (PlatformFiscalDocument) is of the platform and does not count.
"""

from __future__ import annotations

from datetime import datetime
from zoneinfo import ZoneInfo

from billing.models import Subscription
from core import problems
from fiscal.models import FiscalDocument, FiscalEvent

SAO_PAULO = ZoneInfo("America/Sao_Paulo")


def month_start(moment: datetime) -> datetime:
    """The first instant of the month of moment, in São Paulo"""
    local = moment.astimezone(SAO_PAULO)
    return local.replace(day=1, hour=0, minute=0, second=0, microsecond=0)


def month_documents(tenant: str, moment: datetime) -> int:
    """The notas of the company in the month of moment"""
    start = month_start(moment)
    documents = FiscalDocument.objects.of(tenant).filter(created_at__gte=start).count()
    return documents + FiscalEvent.objects.of(tenant).filter(created_at__gte=start).count()


def check_plan(tenant: str, moment: datetime) -> None:
    """409 plan_limit when the notas of the month reached the limit of the plan. Runs in the
    transaction that creates the nota, with the subscription locked, so two notas at once are
    counted one after the other. A company without a subscription has no limit."""
    row = Subscription.objects.select_for_update(of=("self",)).select_related("plan").filter(company_id=tenant).first()
    if row is None or row.plan.max_fiscal_documents is None:
        return
    limit = row.plan.max_fiscal_documents
    if month_documents(tenant, moment) >= limit:
        notas = "1 nota" if limit == 1 else f"{limit} notas"
        raise problems.conflict(
            "plan_limit",
            f"O plano {row.plan.name} permite {notas} por mês. Troque de plano em Configurações > Assinatura.",
        )
