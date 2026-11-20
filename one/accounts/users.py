"""
The users of the company (docs/04 §2): its memberships and the invitations to join it, with the
statuses, codes and messages of the Go API.
"""

from __future__ import annotations

from datetime import timedelta
from decimal import Decimal, InvalidOperation

from django.conf import settings
from django.db import transaction

from accounts import catalog, memberships
from accounts.models import Company, Invitation, Membership, User
from accounts.passwords import policy_errors
from accounts.views import client_of, invalid_credentials, issue, mfa_on
from core import access, audit, mail, problems
from core.audit import Tx, now
from core.http import body_of, created_json, no_content, ok, optional_object, origin_of, page_response, paging, required
from core.ids import new_id, parse_uuid, path_id
from core.json import instant, scaled
from core.resources import View
from core.spec import EMAIL, NOT_BLANK, Errors, check, max_len
from registers.models import Store


def role_views(roles) -> list[dict]:
    return [{"id": str(r.id), "code": r.code, "name": r.name} for r in sorted(roles, key=lambda r: r.code)]


def view(m: Membership) -> dict:
    user = m.user
    return {
        "id": str(m.id),
        "user": {"id": str(user.id), "name": user.name, "email": user.email, "mfaEnabled": mfa_on(user.id)}
        if user
        else None,
        "roles": role_views(m.roles.all()),
        "storeIds": [str(s.id) for s in sorted(m.stores.all(), key=lambda s: s.id)],
        "status": m.status,
        "isOwner": m.is_owner,
        "jobTitle": m.job_title,
        "commissionPercent": scaled(m.commission_percent, 4),
        "defaultStoreId": str(m.default_store_id) if m.default_store_id else None,
        "joinedAt": instant(m.joined_at),
    }


def memberships_of(tenant: str):
    return Membership.objects.of(tenant).select_related("user").prefetch_related("roles", "stores")


def answer(tenant: str, id_) -> dict:
    m = memberships_of(tenant).filter(id=id_).first()
    if m is None:
        raise problems.not_found()
    return view(m)


def uuid_list(body: dict, name: str) -> list | None:
    value = body.get(name)
    if value is None:
        return None
    if not isinstance(value, list):
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser uma lista de UUIDs.")
    ids = []
    for item in value:
        parsed = parse_uuid(item) if isinstance(item, str) else None
        if parsed is None:
            raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser uma lista de UUIDs.")
        ids.append(parsed)
    return ids


def stores_of(tenant: str, ids, field: str) -> list[Store]:
    wanted = set(ids)
    found = list(Store.objects.of(tenant).filter(id__in=wanted).order_by("id"))
    if len(found) != len(wanted):
        raise problems.invalid_reference(field)
    return found


class Users(View):
    """GET /v1/users: a page of the memberships, with their user, by the date they joined"""

    def get(self, request):
        _, tenant = access.start(request, "users.read")
        origin = origin_of(request)
        page, size = paging(origin)
        query = memberships_of(tenant)
        total = query.count()
        items = [view(m) for m in query.order_by("joined_at", "id")[page * size : page * size + size]]
        return page_response(origin, items, page, size, total)


class UserItem(View):
    def get(self, request, id):
        _, tenant, id_ = access.start_with_id(request, "users.read", id)
        return ok(answer(tenant, id_))

    def put(self, request, id):
        """The roles, stores, status and work data of a membership; a suspended member's
        sessions in the company end at once"""
        caller = access.authenticate(request)
        id_ = path_id(id)
        body = body_of(request)
        if body is None:
            raise problems.invalid("update", "não deve ser nulo")
        body = optional_object(body)
        role_ids, store_ids = uuid_list(body, "roleIds"), uuid_list(body, "storeIds")
        status = body.get("status")
        job_title = body.get("jobTitle")
        if status is not None and not isinstance(status, str):
            raise problems.bad_request("JSON inválido: o valor de 'status' deve ser um texto.")
        if job_title is not None and not isinstance(job_title, str):
            raise problems.bad_request("JSON inválido: o valor de 'jobTitle' deve ser um texto.")
        percent = body.get("commissionPercent")
        if percent is not None:
            try:
                percent = Decimal(str(percent)) if not isinstance(percent, bool) else None
            except InvalidOperation:
                percent = None
            if percent is None:
                raise problems.bad_request("JSON inválido: o valor de 'commissionPercent' deve ser um número.")
        default_store = body.get("defaultStoreId")
        if default_store is not None:
            default_store = parse_uuid(default_store) if isinstance(default_store, str) else None
            if default_store is None:
                raise problems.bad_request("JSON inválido: o valor de 'defaultStoreId' deve ser um UUID.")
        e = Errors()
        if role_ids is None:
            e.add("roleIds", "não deve ser nulo")
        if status is not None and status not in ("active", "suspended"):
            e.add("status", 'deve corresponder a "active|suspended"')
        check(e, "jobTitle", job_title, [max_len(255)])
        if percent is not None:
            if percent < 0:
                e.add("commissionPercent", "deve ser maior que ou igual à 0")
            if percent > 100:
                e.add("commissionPercent", "deve ser menor que ou igual à 100")
        e.check()
        caller.require("users.update")
        tenant = caller.company()
        with Tx(tenant, caller.user_id) as tx:
            before = memberships_of(tenant).select_for_update(of=("self",)).filter(id=id_).first()
            if before is None:
                raise problems.not_found()
            snapshot_before = memberships.snapshot(before)
            had_owner = any(r.code == catalog.OWNER for r in before.roles.all())
            roles = memberships.roles_of(tenant, role_ids or [], "roleIds")
            owner_after = any(r.code == catalog.OWNER for r in roles)
            if had_owner != owner_after and not caller.access.owner:
                raise problems.forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.")
            stores = stores_of(tenant, store_ids or [], "storeIds")
            if default_store is not None and not Store.objects.of(tenant).filter(id=default_store).exists():
                raise problems.invalid_reference("defaultStoreId")
            new_status = status or before.status
            if had_owner and before.status == "active" and not (owner_after and new_status == "active"):
                memberships.require_other_owner(tenant)
            was_active = before.status == "active"
            before.status = new_status
            before.job_title = job_title
            before.default_store_id = default_store
            before.commission_percent = (percent or Decimal(0)).quantize(Decimal("0.0001"))
            before.updated_at, before.updated_by = tx.now, tx.actor
            before.save()
            before.roles.set(roles)
            before.stores.set(stores)
            after = memberships_of(tenant).get(id=id_)
            snapshot_after = memberships.snapshot(after)
            if snapshot_after != snapshot_before:
                tx.audit(memberships.ENTITY, after.id, audit.RevType.UPDATE, snapshot_after, [after])
            if after.status != "active":
                from accounts.models import RefreshToken

                RefreshToken.objects.filter(user_id=after.user_id, company_id=tenant, revoked_at__isnull=True).update(
                    revoked_at=tx.now
                )
            elif not was_active:
                check_users(tx)
        return ok(answer(tenant, id_))


class UserRevisions(View):
    def get(self, request, id):
        _, tenant, id_ = access.start_with_id(request, "users.audit", id)
        entries = audit.revisions(tenant, memberships.ENTITY, id_)
        if not entries:
            raise problems.not_found()
        return ok([audit.revision_json(e, e.data) for e in entries])


def check_users(tx) -> None:
    """The users fit the plan of the company (docs/10 §3.3)"""
    from billing.service import check_users as fits

    fits(tx.tenant)


# ---- invitations


def status_of(inv: Invitation) -> str:
    """A pending one past its expiry reads as expired"""
    if inv.status == "pending" and inv.expires_at <= now():
        return "expired"
    return inv.status


def invitation_view(inv: Invitation) -> dict:
    return {
        "id": str(inv.id),
        "email": inv.email,
        "name": inv.name,
        "roleIds": [str(i) for i in inv.role_ids],
        "storeIds": [str(i) for i in inv.store_ids],
        "status": status_of(inv),
        "expiresAt": instant(inv.expires_at),
        "createdAt": instant(inv.created_at),
        "acceptedAt": instant(inv.accepted_at) if inv.accepted_at else None,
    }


def send(tx, inv: Invitation) -> None:
    """A new token and expiry, and the e-mail with the link; the old link stops working"""
    token = access.opaque_token()
    hours = settings.INVITE_TTL_HOURS
    inv.token_hash = access.opaque_hash(token)
    inv.expires_at = tx.now + timedelta(hours=hours)
    inv.status = "pending"
    inv.save(update_fields=["token_hash", "expires_at", "status"])
    trade_name = Company.objects.filter(id=tx.tenant).values_list("trade_name", flat=True).first()
    mail.enqueue(
        inv.email,
        "invite",
        {
            "name": inv.name or "",
            "company": trade_name,
            "link": f"{settings.WEB_URL}/auth/accept-invite?token={token}",
            "hours": str(hours),
        },
    )


def find_invitation(tenant: str, id_) -> Invitation:
    inv = Invitation.objects.select_for_update().filter(company_id=tenant, id=id_).first()
    if inv is None:
        raise problems.not_found()
    return inv


class Invitations(View):
    def get(self, request):
        _, tenant = access.start(request, "users.read")
        rows = Invitation.objects.filter(company_id=tenant).order_by("-created_at", "-id")
        return ok([invitation_view(i) for i in rows])

    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        email_text = body.get("email") if isinstance(body.get("email"), str) else None
        name = body.get("name") if isinstance(body.get("name"), str) else None
        role_ids, store_ids = uuid_list(body, "roleIds"), uuid_list(body, "storeIds")
        e = Errors()
        check(e, "email", email_text, [NOT_BLANK, EMAIL, max_len(255)])
        check(e, "name", name, [max_len(255)])
        if not role_ids:
            e.add("roleIds", "não deve estar vazio")
        e.check()
        caller.require("users.invite")
        email = email_text.strip().lower()
        tenant = caller.company()
        with Tx(tenant, caller.user_id) as tx:
            roles = memberships.roles_of(tenant, role_ids, "roleIds")
            if any(r.code == catalog.OWNER for r in roles) and not caller.access.owner:
                raise problems.forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.")
            stores = stores_of(tenant, store_ids or [], "storeIds")
            if Membership.objects.of(tenant).filter(user__email=email).exists():
                raise problems.conflict("duplicate", "Este e-mail já faz parte da empresa.")
            pending = Invitation.objects.filter(company_id=tenant, email=email, status="pending")
            if pending.filter(expires_at__gt=tx.now).exists():
                raise problems.conflict("duplicate", "Já existe um convite pendente para este e-mail.")
            pending.update(status="expired")
            inv = Invitation.objects.create(
                id=new_id(),
                company_id=tenant,
                email=email,
                name=name,
                role_ids=[r.id for r in roles],
                store_ids=[s.id for s in stores],
                token_hash=access.opaque_hash(access.opaque_token()),
                expires_at=tx.now,
                created_at=tx.now,
                created_by=caller.user_id,
            )
            send(tx, inv)
            check_users(tx)
        return created_json(invitation_view(inv))


class InvitationResend(View):
    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "users.invite", id)
        with Tx(tenant, caller.user_id) as tx:
            inv = find_invitation(tenant, id_)
            current = status_of(inv)
            if current == "accepted":
                raise problems.conflict("conflict", "Este convite já foi aceito.")
            if current not in ("pending", "expired"):
                raise problems.conflict("conflict", "Este convite já foi revogado.")
            send(tx, inv)
            if current == "expired":
                check_users(tx)
        return ok(invitation_view(inv))


class InvitationRevoke(View):
    def delete(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "users.invite", id)
        with transaction.atomic():
            inv = find_invitation(tenant, id_)
            if inv.status == "accepted":
                raise problems.conflict("conflict", "Este convite já foi aceito.")
            inv.status = "revoked"
            inv.save(update_fields=["status"])
        return no_content()


# ---- the link of the invitation (/v1/auth/invitations/{token})


def pending(token: str) -> Invitation:
    inv = Invitation.objects.filter(
        token_hash=access.opaque_hash(token), status="pending", expires_at__gt=now()
    ).first()
    if inv is None:
        raise problems.not_found()
    return inv


class InvitationLink(View):
    def get(self, request, token):
        inv = pending(token)
        company = Company.objects.filter(id=inv.company_id).first()
        if company is None:
            raise problems.not_found()
        return ok(
            {
                "companyName": company.trade_name,
                "email": inv.email,
                "hasAccount": User.objects.filter(email=inv.email).exists(),
                "expiresAt": instant(inv.expires_at),
            }
        )


class AcceptInvitation(View):
    """Without an account, name and password create one; with one, the caller is signed in as
    that user or gives its password"""

    def post(self, request, token):
        caller = access.maybe_authenticate(request)
        body = optional_object(body_of(request))
        name = body.get("name") if isinstance(body.get("name"), str) else None
        password = body.get("password") if isinstance(body.get("password"), str) else None
        inv = pending(token)
        existing = User.objects.filter(email=inv.email).first()
        signed_in = caller.user_id if caller else None
        if existing is None:
            errs = Errors()
            if name is None or not name.strip():
                errs.add("name", "Informe o nome.")
            for message in policy_errors(password, inv.email):
                errs.add("password", message)
            errs.check()
        else:
            if (signed_in is None or signed_in != existing.id) and (
                password is None or not existing.check_password(password)
            ):
                raise invalid_credentials()
            if Membership.objects.filter(user=existing, tenant_id=inv.company_id).exists():
                raise problems.conflict("duplicate", "Você já faz parte desta empresa.")
        with Tx(inv.company_id, signed_in) as tx:
            if existing is None:
                from allauth.account.models import EmailAddress

                user = User(id=new_id(), created_at=tx.now, updated_at=tx.now, name=name.strip(), email=inv.email)
                user.set_password(password)
                user.save(force_insert=True)
                EmailAddress.objects.create(user=user, email=inv.email, primary=True, verified=True)
            else:
                user = existing
            locked = Invitation.objects.select_for_update().get(id=inv.id)
            if locked.status != "pending":
                raise problems.not_found()
            locked.status, locked.accepted_at, locked.accepted_user_id = "accepted", tx.now, user.id
            locked.save(update_fields=["status", "accepted_at", "accepted_user_id"])
            from accounts.models import Role

            roles = list(Role.objects.of(inv.company_id).filter(id__in=inv.role_ids))
            stores = list(Store.objects.of(inv.company_id).filter(id__in=inv.store_ids))
            memberships.create(tx, user, roles, stores)
            check_users(tx)
        # An existing user who proves the password, not the session, passes the second factor too
        if existing is not None and (signed_in is None or signed_in != existing.id) and mfa_on(user.id):
            from accounts.mfa import challenge

            return ok(challenge(user.id, inv.company_id))
        with transaction.atomic():
            response, _ = issue(User.objects.get(id=user.id), inv.company_id, None, client_of(request))
        return ok(response)
