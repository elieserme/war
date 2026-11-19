"""
The cache of the access of a membership (core.access.read_access): its roles, permissions, stores
and statuses, read on every request, kept in the shared cache (Redis) for ACCESS_CACHE_SECONDS.

The key carries a generation of the company: any change that the access depends on (the
membership, its roles and stores, the permissions of a role, the company, the user, the
subscription) bumps the generation of the companies it touches after the commit, so the next
request reads the database again. A request that read the old rows before the commit cached them
under the old generation, which nobody asks for any more. The TTL is the backstop for a change made
outside the ORM's signals (a bulk update elsewhere calls changed() itself).
"""

from __future__ import annotations

import logging

from django.conf import settings
from django.core.cache import cache
from django.db import transaction
from django.db.models.signals import m2m_changed, post_delete, post_save

log = logging.getLogger("decisao")


def enabled() -> bool:
    return settings.ACCESS_CACHE_SECONDS > 0


def _generation_key(company: str) -> str:
    return f"access:gen:{company}"


def key(company: str, membership) -> str:
    generation = cache.get(_generation_key(company)) or 0
    return f"access:{company}:{generation}:{membership}"


def changed(*companies: str) -> None:
    """The access of these companies changed: after the commit, their cached accesses are stale"""
    companies = tuple({c for c in companies if c})
    if not companies or not enabled():
        return

    def bump():
        for company in companies:
            k = _generation_key(company)
            try:
                cache.add(k, 0, timeout=None)
                try:
                    cache.incr(k)
                except ValueError:  # evicted between add and incr
                    cache.set(k, 1, timeout=None)
            except Exception:  # the cache is down: what it held expires by ACCESS_CACHE_SECONDS
                log.warning("Could not invalidate the cached accesses of %s", company, exc_info=True)

    transaction.on_commit(bump)


def changed_user(user_id) -> None:
    """A user changed (blocked, unblocked): every company they belong to"""
    from accounts.models import Membership

    changed(*Membership.objects.filter(user_id=user_id).values_list("tenant_id", flat=True))


# ---- the signals of the ORM


def _tenant_of(instance):
    return getattr(instance, "tenant_id", None)


def _on_tenant_row(sender, instance, **kwargs):
    changed(_tenant_of(instance))


def _on_company(sender, instance, **kwargs):
    changed(instance.pk)


def _on_subscription(sender, instance, **kwargs):
    changed(instance.company_id)


def _on_user(sender, instance, update_fields=None, **kwargs):
    # A signin saves last_login and the counters, which the access does not read
    if update_fields and not set(update_fields) & {"is_active", "blocked_at"}:
        return
    if kwargs.get("created"):
        return
    changed_user(instance.pk)


def _on_m2m(sender, instance, **kwargs):
    if kwargs.get("action", "").startswith("pre_"):
        return
    tenant = _tenant_of(instance)
    if tenant is None:
        # The permissions of a Group: the role of the group names the company
        role = getattr(instance, "role", None)
        tenant = getattr(role, "tenant_id", None)
    changed(tenant)


def connect() -> None:
    from django.contrib.auth.models import Group

    from accounts import models
    from billing.models import Subscription
    from registers.models import Store

    for model in (models.Membership, models.MembershipRole, models.MembershipStore, models.Role, Store):
        post_save.connect(_on_tenant_row, sender=model, dispatch_uid=f"access-{model.__name__}-save")
        post_delete.connect(_on_tenant_row, sender=model, dispatch_uid=f"access-{model.__name__}-delete")
    for signal in (post_save, post_delete):
        signal.connect(_on_company, sender=models.Company, dispatch_uid=f"access-company-{id(signal)}")
        signal.connect(_on_subscription, sender=Subscription, dispatch_uid=f"access-subscription-{id(signal)}")
    post_save.connect(_on_user, sender=models.User, dispatch_uid="access-user-save")
    for through in (models.Membership.roles.through, models.Membership.stores.through, Group.permissions.through):
        m2m_changed.connect(_on_m2m, sender=through, dispatch_uid=f"access-m2m-{through.__name__}")
