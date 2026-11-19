"""
The retention of companies, as the Go API's tenancy/retention.go: a company nobody got tokens for
(signin, refresh, switch-tenant, accepting an invitation) for TENANT_INACTIVE_DAYS (90) is deleted
with its records, sessions, memberships, invitations and files. Its active owners are warned by
e-mail 14 and 7 days before; any access cancels the countdown. Each step waits 7 days after the
previous warning, so a job that was down never deletes a company whose owners were not warned in
time. A company that paid in the last 90 days is never deleted. The users stay.
"""

from __future__ import annotations

import logging
from datetime import datetime, timedelta

from django.conf import settings
from django.core.files.storage import default_storage
from django.db import transaction
from django.db.models import Exists, OuterRef, Q

from accounts import access_cache, catalog
from accounts.models import Company, CompanyDeletion, Membership, User
from billing.service import day
from core import mail

log = logging.getLogger("decisao")
DAY = timedelta(days=1)


def paid_since(moment: datetime):
    """A company that paid after the moment"""
    from billing.models import Subscription

    return Exists(Subscription.objects.filter(company_id=OuterRef("id"), last_paid_at__gt=moment))


def retain(moment: datetime) -> tuple[int, int]:
    """One pass at the moment: the companies warned and deleted"""
    days = settings.TENANT_INACTIVE_DAYS
    # The first warning at days - 14; the second 7 days later; the deletion 7 days after that,
    # and never before days
    due = (
        Company.objects.filter(last_access_at__lt=moment - (days - 14) * DAY)
        .filter(Q(inactivity_warnings=0) | Q(inactivity_warned_at__lte=moment - 7 * DAY))
        .exclude(paid_since(moment - 90 * DAY))
        .order_by("last_access_at")
    )
    warned = deleted = 0
    for c in list(due):
        idle = moment - c.last_access_at
        if c.inactivity_warnings >= 2 and idle >= days * DAY:
            if delete_company(c.id, moment):
                deleted += 1
        elif c.inactivity_warnings < 2 and warn(c, moment):
            warned += 1
    return warned, deleted


def warn(seen: Company, moment: datetime) -> bool:
    """E-mails the active owners, unless the company was used meanwhile"""
    with transaction.atomic():
        c = Company.objects.select_for_update().filter(id=seen.id).first()
        if c is None or c.last_access_at != seen.last_access_at or c.inactivity_warnings != seen.inactivity_warnings:
            return False
        # The deletion: days after the last access, and at least 7 days after this warning
        delete_at = c.last_access_at + settings.TENANT_INACTIVE_DAYS * DAY
        delete_at = max(delete_at, moment + (7 if c.inactivity_warnings == 1 else 14) * DAY)
        left = int((delete_at - moment).total_seconds() / 86400 + 0.5)
        owners = (
            Membership.objects.filter(tenant_id=c.id, status="active", roles__code=catalog.OWNER)
            .select_related("user")
            .order_by("user__email")
            .distinct()
        )
        for m in owners:
            mail.enqueue(
                m.user.email,
                "company_inactive",
                {
                    "name": m.user.name,
                    "company": c.trade_name,
                    "days": str(left),
                    "inactiveDays": str((moment - c.last_access_at).days),
                    "deleteOn": day(delete_at),
                    "link": settings.WEB_URL,
                },
            )
        Company.objects.filter(id=c.id).update(
            inactivity_warnings=c.inactivity_warnings + 1, inactivity_warned_at=moment
        )
    log.info("Warned the owners of an inactive company %s (warning %d)", c.id, c.inactivity_warnings + 1)
    return True


def delete_company(company: str, moment: datetime) -> bool:
    """Removes the company, unless it was used meanwhile or paid: every record of it (the cascades
    of tenant), its sessions, memberships, invitations and history, then its files. Its users stay.
    It cannot be undone."""
    from reversion.models import Revision

    with transaction.atomic():
        c = Company.objects.select_for_update().filter(id=company).first()
        if c is None:
            return False
        idle = moment - c.last_access_at if c.last_access_at else None
        if (idle is not None and idle < settings.TENANT_INACTIVE_DAYS * DAY) or c.inactivity_warnings < 2:
            return False
        if Company.objects.filter(id=company).filter(paid_since(moment - 90 * DAY)).exists():
            return False
        others = Membership.objects.filter(user_id=OuterRef("user_id")).exclude(tenant_id=company)
        users_left = Membership.objects.filter(tenant_id=company).exclude(Exists(others)).count()
        User.objects.filter(last_tenant_id=company).update(last_tenant=None)
        access_cache.changed(company)
        # The revisions of its history (their versions go with them), its rows, then the company
        Revision.objects.filter(entries__tenant_id=company).delete()
        delete_rows(company)
        c.delete()
        deletion = CompanyDeletion.objects.create(
            company_id=company,
            trade_name=c.trade_name,
            last_access_at=c.last_access_at,
            deleted_at=moment,
            users_left=users_left,
        )
    # The files go after the commit: a failure leaves orphans behind, never the company
    try:
        files = delete_prefix(company + "/")
    except OSError:
        log.warning("Could not delete all the files of a deleted company %s", company, exc_info=True)
        files = 0
    CompanyDeletion.objects.filter(id=deletion.id).update(files_deleted=files)
    log.info("Deleted an inactive company %s (users left %d, files %d)", company, users_left, files)
    return True


def delete_prefix(prefix: str) -> int:
    """Deletes every file under the prefix of the storage: how many"""
    count = 0
    try:
        folders, files = default_storage.listdir(prefix)
    except FileNotFoundError, NotADirectoryError:
        return 0
    for name in files:
        default_storage.delete(prefix + name)
        count += 1
    for folder in folders:
        count += delete_prefix(f"{prefix}{folder}/")
    return count


def delete_rows(company: str) -> None:
    """
    Every row of the company: the rows that point to its rows (the links of the memberships), then
    the rows of each table with its tenant. The tables keep PROTECT between them (a store with
    sales is not deleted alone), which Django's collector checks row by row; here the whole company
    goes at once, so each table is deleted straight (QuerySet._raw_delete, no collector) and the
    foreign keys, deferred by Django to the commit, see it consistent then.
    """
    from django.apps import apps

    tenant_models = [m for m in apps.get_models() if is_tenant(m)]
    for model in apps.get_models():
        if model in tenant_models or model._meta.proxy:
            continue
        links = Q()
        for field in model._meta.concrete_fields:
            if field.is_relation and field.related_model in tenant_models:
                links |= Q(**{f"{field.name}__tenant_id": company})
        if links:
            query = model.objects.filter(links)
            query._raw_delete(query.db)
    for model in tenant_models:
        query = model.objects.filter(tenant_id=company)
        query._raw_delete(query.db)


def is_tenant(model) -> bool:
    field = next((f for f in model._meta.concrete_fields if f.name == "tenant"), None)
    return field is not None and field.is_relation and field.related_model is Company and not model._meta.proxy
