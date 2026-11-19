"""
The memberships of a company (docs/04 §2): a user in the company, its roles, the stores it may
operate (none means all) and whether it is active. The last active owner can never be removed,
suspended or lose the owner role (docs/04 §2.2).
"""

from __future__ import annotations

from decimal import Decimal

from accounts import catalog
from accounts.models import Membership, Role
from core import problems
from core.json import instant, scaled
from core.models import RevType

ENTITY = "Membership"


def snapshot(m: Membership) -> dict:
    """The membership as the history keeps it"""
    roles = sorted(m.roles.all(), key=lambda r: r.code)
    return {
        "id": str(m.id),
        "userId": str(m.user_id),
        "status": m.status,
        "isOwner": m.is_owner,
        "jobTitle": m.job_title,
        "commissionPercent": scaled(m.commission_percent, 4),
        "defaultStoreId": str(m.default_store_id) if m.default_store_id else None,
        "joinedAt": instant(m.joined_at),
        "roles": [{"id": str(r.id), "code": r.code, "name": r.name} for r in roles],
        "stores": [{"id": str(s)} for s in sorted(m.stores.values_list("id", flat=True))],
    }


def create(tx, user, roles: list[Role], stores: list, owner: bool = False) -> Membership:
    """A new active membership of the user, with the roles and stores, and its history"""
    m = Membership.objects.create(
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        updated_at=tx.now,
        updated_by=tx.actor,
        user=user,
        status="active",
        is_owner=owner,
        commission_percent=Decimal("0.0000"),
        joined_at=tx.now,
    )
    m.roles.set(roles)
    m.stores.set(stores)
    tx.audit(ENTITY, m.id, RevType.CREATE, snapshot(m), [m])
    return m


def roles_of(tenant: str, ids, field: str) -> list[Role]:
    """The roles of the ids, each of this company, or 422 invalid_reference"""
    wanted = set(ids)
    found = list(Role.objects.of(tenant).filter(id__in=wanted).order_by("code"))
    if len(found) != len(wanted):
        raise problems.invalid_reference(field)
    return found


def require_other_owner(tenant: str) -> None:
    """409 last_owner unless another active owner remains"""
    owners = Membership.objects.of(tenant).filter(status="active", roles__code=catalog.OWNER).distinct().count()
    if owners <= 1:
        raise problems.conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.")
