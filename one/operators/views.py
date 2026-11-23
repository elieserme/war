"""
The routes of the operators (docs/10 §3-4) under /v1/platform: the companies with their block, the
user accounts, the platform accounts, the audit, the plans, the subscriptions and the invoices of
every company. Every change is audited in its transaction.
"""

from __future__ import annotations

from decimal import Decimal, InvalidOperation

from django.db import transaction
from django.db.models import Count, Q
from django.urls import path

from accounts import access_cache
from accounts.models import Company, Membership, RefreshToken, User
from accounts.passwords import policy_errors
from accounts.views import normalize_email
from billing import mercadopago, service
from billing.models import CompanyCredit, Invoice, Plan, Subscription
from core import problems
from core.audit import now
from core.http import body_of, flag, ok, optional_object, origin_of, page_response, paging, required, text_of
from core.ids import path_id
from core.json import instant, scaled
from core.resources import View
from core.spec import EMAIL, NOT_BLANK, NOT_NULL, Errors, check, max_len, parse_instant, pattern
from operators import auth
from operators.auth import audit, operator
from operators.models import PlatformAudit, PlatformSession


def page_of(request, query, order, view):
    origin = origin_of(request)
    page, size = paging(origin)
    total = query.count()
    rows = list(query.order_by(*order)[page * size : page * size + size])
    return page_response(origin, view(rows), page, size, total)


def reason_of(request) -> str:
    """The reason of a block: required, kept and shown"""
    body = optional_object(body_of(request))
    reason = text_of(body, "reason")
    e = Errors()
    check(e, "reason", reason, [NOT_BLANK, max_len(500)])
    e.check()
    return reason.strip()


def opt(value):
    return instant(value) if value else None


# ---- the companies


def company_rows(rows: list[Company]) -> list[dict]:
    ids = [c.id for c in rows]
    members = dict(
        Membership.objects.filter(tenant_id__in=ids, status="active")
        .values("tenant_id")
        .annotate(n=Count("id"))
        .values_list("tenant_id", "n")
    )
    owners: dict[str, list[str]] = {}
    for tenant, address in (
        Membership.objects.filter(tenant_id__in=ids, status="active", roles__code="owner")
        .order_by("user__email")
        .values_list("tenant_id", "user__email")
        .distinct()
    ):
        owners.setdefault(tenant, []).append(address)
    subscriptions = {s.company_id: s for s in Subscription.objects.filter(company_id__in=ids).select_related("plan")}
    out = []
    for c in rows:
        s = subscriptions.get(c.id)
        out.append(
            {
                "id": c.id,
                "cnpj": c.id,
                "tradeName": c.trade_name,
                "legalName": c.legal_name,
                "status": c.status,
                "email": c.email,
                "createdAt": opt(c.created_at),
                "lastAccessAt": opt(c.last_access_at),
                "blockedAt": opt(c.blocked_at),
                "blockedReason": c.blocked_reason,
                "members": members.get(c.id, 0),
                "owners": ", ".join(owners[c.id]) if c.id in owners else None,
                "plan": s.plan.name if s else None,
                "subscriptionStatus": s.status if s else None,
                "trialEndsAt": opt(s.trial_ends_at) if s else None,
            }
        )
    return out


class Companies(View):
    """GET /v1/platform/companies?q=&status=&subscription=: the newest first"""

    def get(self, request):
        operator(request)
        o = origin_of(request)
        query = Company.objects.all()
        q = (o.param("q") or "").strip()
        if q:
            query = query.filter(
                Q(trade_name__icontains=q) | Q(legal_name__icontains=q) | Q(id__icontains=q) | Q(email__icontains=q)
            )
        if o.param("status"):
            query = query.filter(status=o.param("status"))
        if o.param("subscription"):
            query = query.filter(subscription__status=o.param("subscription"))
        from django.db.models import F

        return page_of(request, query, [F("created_at").desc(nulls_last=True), "id"], company_rows)


def company_detail(id: str) -> dict:
    from registers.models import Store

    company = Company.objects.filter(id=id).first()
    if company is None:
        raise problems.not_found()
    view = company_rows([company])[0]
    view["stores"] = Store.objects.filter(tenant_id=id).count()
    s = service.load(id)
    view["subscription"] = service.subscription_view(s) if s else None
    last = service.invoices().filter(company_id=id).exclude(status="void").order_by("-period_start", "-number")[:12]
    view["invoices"] = [service.invoice_view(i) for i in last]
    memberships = (
        Membership.objects.filter(tenant_id=id).select_related("user").prefetch_related("roles").order_by("user__name")
    )
    users = []
    for m in memberships:
        roles = sorted(r.code for r in m.roles.all())
        users.append(
            {
                "userId": str(m.user_id),
                "name": m.user.name,
                "email": m.user.email,
                "status": m.status,
                "roles": roles,
                "blockedAt": opt(m.user.blocked_at),
                "lastLoginAt": opt(m.user.last_login),
            }
        )
    users.sort(key=lambda u: "owner" not in u["roles"])
    view["users"] = users
    return view


class CompanyView(View):
    def get(self, request, id):
        operator(request)
        return ok(company_detail(id))


def set_company(request, id: str, block: bool):
    caller = operator(request)
    reason = reason_of(request) if block else None
    with transaction.atomic():
        moment = now()
        company = Company.objects.select_for_update().filter(id=id).first()
        if company is None:
            raise problems.not_found()
        if company.status == "cancelled":
            raise problems.conflict("company_cancelled", "A empresa foi cancelada.")
        if block:
            company.status, company.blocked_at, company.blocked_reason = "suspended", moment, reason
            RefreshToken.objects.filter(company_id=id, revoked_at__isnull=True).update(revoked_at=moment)
        else:
            company.status, company.blocked_at, company.blocked_reason = "active", None, None
        company.save(update_fields=["status", "blocked_at", "blocked_reason"])
        if block:
            audit(caller, "company.blocked", "company", id, {"reason": reason})
        else:
            audit(caller, "company.unblocked", "company", id)
    return ok(company_detail(id))


class BlockCompany(View):
    def post(self, request, id):
        return set_company(request, id, True)


class UnblockCompany(View):
    def post(self, request, id):
        return set_company(request, id, False)


# ---- the user accounts of the companies


def users():
    """The people of the companies (not the platform accounts)"""
    return User.objects.filter(is_staff=False)


def user_rows(rows: list[User]) -> list[dict]:
    counts = dict(
        Membership.objects.filter(user_id__in=[u.id for u in rows])
        .values("user_id")
        .annotate(n=Count("id"))
        .values_list("user_id", "n")
    )
    from allauth.mfa.models import Authenticator

    totp = Authenticator.objects.filter(user_id__in=[u.id for u in rows], type=Authenticator.Type.TOTP)
    mfa = {a.user_id for a in totp if a.data.get("enabled_at")}
    return [
        {
            "id": str(u.id),
            "name": u.name,
            "email": u.email,
            "createdAt": opt(u.created_at),
            "lastLoginAt": opt(u.last_login),
            "blockedAt": opt(u.blocked_at),
            "blockedReason": u.blocked_reason,
            "mfaEnabled": u.id in mfa,
            "companies": counts.get(u.id, 0),
        }
        for u in rows
    ]


class Users(View):
    """GET /v1/platform/users?q=&blocked=true"""

    def get(self, request):
        operator(request)
        o = origin_of(request)
        query = users()
        q = (o.param("q") or "").strip()
        if q:
            query = query.filter(Q(name__icontains=q) | Q(email__icontains=q))
        if flag(o, "blocked"):
            query = query.filter(blocked_at__isnull=False)
        from django.db.models import F

        return page_of(request, query, [F("created_at").desc(nulls_last=True), "id"], user_rows)


def user_detail(id_) -> dict:
    user = users().filter(id=id_).first()
    if user is None:
        raise problems.not_found()
    view = user_rows([user])[0]
    view["sessions"] = (
        RefreshToken.objects.filter(user_id=id_, revoked_at__isnull=True, expires_at__gt=now())
        .values("family_id")
        .distinct()
        .count()
    )
    memberships = (
        Membership.objects.filter(user_id=id_)
        .select_related("tenant")
        .prefetch_related("roles")
        .order_by("tenant__trade_name")
    )
    view["memberships"] = [
        {
            "companyId": m.tenant_id,
            "tradeName": m.tenant.trade_name,
            "companyStatus": m.tenant.status,
            "status": m.status,
            "roles": sorted(r.code for r in m.roles.all()),
        }
        for m in memberships
    ]
    return view


class UserView(View):
    def get(self, request, id):
        operator(request)
        return ok(user_detail(path_id(id)))


def set_user(request, id: str, action: str):
    caller = operator(request)
    id_ = path_id(id)
    reason = reason_of(request) if action == "user.blocked" else None
    with transaction.atomic():
        moment = now()
        if not users().filter(id=id_).exists():
            raise problems.not_found()
        data = {}
        if action == "user.blocked":
            data["reason"] = reason
            User.objects.filter(id=id_).update(blocked_at=moment, blocked_reason=reason)
        elif action == "user.unblocked":
            User.objects.filter(id=id_).update(blocked_at=None, blocked_reason=None)
        if action in ("user.blocked", "user.unblocked"):
            access_cache.changed_user(id_)
        if action != "user.unblocked":
            RefreshToken.objects.filter(user_id=id_, revoked_at__isnull=True).update(revoked_at=moment)
        audit(caller, action, "user", str(id_), data)
    return ok(user_detail(id_))


class BlockUser(View):
    def post(self, request, id):
        return set_user(request, id, "user.blocked")


class UnblockUser(View):
    def post(self, request, id):
        return set_user(request, id, "user.unblocked")


class SignoutUser(View):
    def post(self, request, id):
        return set_user(request, id, "user.signed_out")


# ---- the platform accounts


class Accounts(View):
    def get(self, request):
        operator(request)
        from django.db.models import Case, IntegerField, Value, When

        rows = auth.accounts().annotate(
            blocked=Case(When(blocked_at__isnull=False, then=Value(1)), default=Value(0), output_field=IntegerField())
        )
        return ok([auth.account_view(u) for u in rows.order_by("blocked", "name")])

    def post(self, request):
        """An operator, with a first password"""
        caller = operator(request)
        body = required(body_of(request))
        email, name, password = text_of(body, "email"), text_of(body, "name"), text_of(body, "password")
        e = Errors()
        check(e, "email", email, [NOT_BLANK, EMAIL, max_len(255)])
        check(e, "name", name, [NOT_BLANK, max_len(255)])
        check(e, "password", password, [NOT_NULL])
        e.check()
        email = normalize_email(email)
        for message in policy_errors(password, email):
            e.add("password", message)
        e.check()
        with transaction.atomic():
            user = auth.create_account(caller, email, name.strip(), password)
        from core.http import created

        return created(auth.account_view(user), f"/v1/platform/accounts/{user.id}")


def change_account(request, id: str, action: str, change, caller=None):
    caller = caller or operator(request)
    id_ = path_id(id)
    with transaction.atomic():
        moment = now()
        user = auth.accounts().select_for_update(of=("self",)).filter(id=id_).first()
        if user is None:
            raise problems.not_found()
        change(user, moment)
        audit(caller, action, "account", str(id_))
        user.refresh_from_db()
    return ok(auth.account_view(user))


def end_sessions(user, moment) -> None:
    PlatformSession.objects.filter(account_id=user.id, revoked_at__isnull=True).update(revoked_at=moment)


class AccountView(View):
    def put(self, request, id):
        """The name"""
        caller = operator(request)
        body = required(body_of(request))
        name = text_of(body, "name")
        e = Errors()
        check(e, "name", name, [NOT_BLANK, max_len(255)])
        e.check()

        def rename(user, moment):
            User.objects.filter(id=user.id).update(name=name.strip(), updated_at=moment)

        return change_account(request, id, "account.updated", rename, caller)


class BlockAccount(View):
    """Its sessions end; never itself, nor the last active operator"""

    def post(self, request, id):
        caller = operator(request)

        def block(user, moment):
            if user.id == caller.account_id:
                raise problems.conflict("self", "Você não pode bloquear a própria conta.")
            if auth.role_of(user) == "operator" and user.blocked_at is None:
                others = (
                    auth.accounts()
                    .filter(groups__name=auth.GROUPS["operator"], blocked_at__isnull=True)
                    .exclude(id=user.id)
                )
                if not others.exists():
                    raise problems.conflict("last_operator", "A plataforma precisa de ao menos um operador ativo.")
            User.objects.filter(id=user.id).update(blocked_at=moment, updated_at=moment)
            end_sessions(user, moment)

        return change_account(request, id, "account.blocked", block, caller)


class UnblockAccount(View):
    def post(self, request, id):
        def unblock(user, moment):
            User.objects.filter(id=user.id).update(
                blocked_at=None, failed_login_count=0, locked_until=None, updated_at=moment
            )

        return change_account(request, id, "account.unblocked", unblock)


class ResetMFA(View):
    """The second factor off (a lost phone): the next sign-in sets it up again; its sessions end"""

    def post(self, request, id):
        from allauth.mfa.models import Authenticator

        def reset(user, moment):
            Authenticator.objects.filter(user_id=user.id, type=Authenticator.Type.TOTP).delete()
            User.objects.filter(id=user.id).update(updated_at=moment)
            end_sessions(user, moment)

        return change_account(request, id, "mfa.reset", reset)


class Audit(View):
    """GET /v1/platform/audit?accountId=&targetType=&targetId=: the newest first"""

    def get(self, request):
        from core.http import uuid_param

        operator(request)
        o = origin_of(request)
        query = PlatformAudit.objects.select_related("account")
        account = uuid_param(o, "accountId")
        if account is not None:
            query = query.filter(account_id=account)
        if o.param("targetType"):
            query = query.filter(target_type=o.param("targetType"))
        if o.param("targetId"):
            query = query.filter(target_id=o.param("targetId"))

        def view(rows):
            return [
                {
                    "id": str(r.id),
                    "accountId": str(r.account_id) if r.account_id else None,
                    "accountName": r.account.name if r.account else None,
                    "accountEmail": r.account.email if r.account else None,
                    "action": r.action,
                    "targetType": r.target_type,
                    "targetId": r.target_id,
                    "data": r.data,
                    "ip": r.ip,
                    "createdAt": instant(r.created_at),
                }
                for r in rows
            ]

        return page_of(request, query, ["-created_at", "-id"], view)


# ---- the plans


def decimal_of(body: dict, name: str) -> Decimal | None:
    """A number or a text of a number; None when absent or null, 400 otherwise"""
    value = body.get(name)
    if value is None:
        return None
    if isinstance(value, bool) or not isinstance(value, (str, int, Decimal)):
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser um número.")
    try:
        number = Decimal(str(value))
    except InvalidOperation:
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser um número.") from None
    if not number.is_finite():
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser um número.")
    return number


def int_of(body: dict, name: str) -> int | None:
    value = body.get(name)
    if value is None:
        return None
    if isinstance(value, bool) or not isinstance(value, (int, Decimal)) or int(value) != value:
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser um número inteiro.")
    return int(value)


def read_plan(request) -> dict:
    from core.http import bool_of

    body = required(body_of(request))
    r = {
        "code": text_of(body, "code"),
        "name": text_of(body, "name"),
        "description": text_of(body, "description"),
        "price": decimal_of(body, "price"),
        "maxUsers": int_of(body, "maxUsers"),
        "maxStores": int_of(body, "maxStores"),
        "maxFiscalDocuments": int_of(body, "maxFiscalDocuments"),
        "active": bool_of(body, "active"),
        "public": bool_of(body, "public"),
        "isDefault": bool_of(body, "isDefault"),
        "sortOrder": int_of(body, "sortOrder"),
    }
    e = Errors()
    check(
        e,
        "code",
        r["code"],
        [NOT_BLANK, max_len(50), pattern(r"^[a-z0-9_-]+$", "só letras minúsculas, números, - e _")],
    )
    check(e, "name", r["name"], [NOT_BLANK, max_len(100)])
    check(e, "description", r["description"], [max_len(500)])
    p = r["price"]
    if p is None:
        e.add("price", "não deve ser nulo")
    elif p < 0:
        e.add("price", "deve ser maior que ou igual à 0")
    elif p != p.quantize(Decimal("0.01")):
        e.add("price", "no máximo 2 casas decimais")
    elif p >= Decimal(10) ** 10:
        e.add("price", "grande demais")
    for name in ("maxUsers", "maxStores", "maxFiscalDocuments"):
        if r[name] is not None and r[name] < 1:
            e.add(name, "deve ser maior que ou igual à 1, ou nulo (sem limite)")
    r["active"] = True if r["active"] is None else r["active"]
    r["public"] = True if r["public"] is None else r["public"]
    r["isDefault"] = bool(r["isDefault"])
    r["sortOrder"] = r["sortOrder"] or 0
    if r["isDefault"] and not (r["active"] and r["public"]):
        e.add("isDefault", "o plano padrão é ativo e público")
    e.check()
    r["code"], r["name"] = r["code"].strip(), r["name"].strip()
    return r


def save_plan(plan: Plan, r: dict, create: bool, moment) -> None:
    """A new default takes the place of the old; the default is never left without another"""
    if Plan.objects.filter(code=r["code"]).exclude(id=plan.id).exists():
        raise problems.conflict("duplicate", "Já existe um plano com este código.")
    if not create and not r["isDefault"] and plan.is_default:
        raise problems.invalid("isDefault", "marque outro plano como padrão antes")
    if r["isDefault"]:
        Plan.objects.filter(is_default=True).exclude(id=plan.id).update(is_default=False, updated_at=moment)
    plan.code, plan.name, plan.description, plan.price = r["code"], r["name"], r["description"], r["price"]
    plan.max_users, plan.max_stores, plan.active, plan.public = r["maxUsers"], r["maxStores"], r["active"], r["public"]
    plan.is_default, plan.sort_order = r["isDefault"], r["sortOrder"]
    plan.max_fiscal_documents = r["maxFiscalDocuments"]
    if create:
        plan.created_at = moment
        plan.save(force_insert=True)
    else:
        plan.updated_at = moment
        plan.save()


class Plans(View):
    def get(self, request):
        """Every plan, with how many companies are on it"""
        operator(request)
        counts = dict(
            Subscription.objects.exclude(status="canceled")
            .values("plan_id")
            .annotate(n=Count("company_id"))
            .values_list("plan_id", "n")
        )
        plans = Plan.objects.order_by("-active", "sort_order", "price")
        return ok([service.plan_view(p) | {"companies": counts.get(p.id, 0)} for p in plans])

    def post(self, request):
        from core.http import created

        caller = operator(request)
        r = read_plan(request)
        with transaction.atomic():
            plan = Plan()
            save_plan(plan, r, True, now())
            audit(caller, "plan.created", "plan", str(plan.id), {"code": r["code"]})
        return created(service.plan_view(plan), f"/v1/platform/plans/{plan.id}")


class PlanView(View):
    def put(self, request, id):
        """The whole plan; a new price is charged from the next invoice of each company on it"""
        caller = operator(request)
        id_ = path_id(id)
        r = read_plan(request)
        with transaction.atomic():
            plan = Plan.objects.select_for_update().filter(id=id_).first()
            if plan is None:
                raise problems.not_found()
            save_plan(plan, r, False, now())
            audit(caller, "plan.updated", "plan", str(id_), {"code": r["code"], "price": scaled(r["price"], 2)})
            plan.refresh_from_db()
        return ok(service.plan_view(plan))


# ---- the subscription of a company


def change_subscription(request, id: str, action: str, change, caller):
    import re

    if not re.fullmatch(r"[0-9A-Z]{12}[0-9]{2}", id):
        raise problems.not_found()
    with transaction.atomic():
        moment = now()
        s = service.load(id, lock=True)
        if s is None:
            raise problems.not_found()
        data = change(s, moment)
        audit(caller, action, "company", id, data)
    return ok(company_detail(id))


def repriced(company: str, moment) -> None:
    """The open invoices priced again after a change of the subscription, and settled"""
    s = service.load(company)
    if s is None:
        return
    service.reprice(s, moment)
    service.settle(service.load(company), moment)


class CompanyPlan(View):
    """The operator moves the company to any active plan now (public or not), even when its usage
    passes the limits (it then only cannot grow); a change scheduled by the owner is dropped"""

    def post(self, request, id):
        from billing.views import plan_id_of

        caller = operator(request)
        plan_id = plan_id_of(body_of(request))

        def change(s, moment):
            plan = Plan.objects.filter(id=plan_id, active=True).first()
            if plan is None:
                raise problems.invalid_reference("planId")
            data = {"from": s.row.plan.code, "to": plan.code}
            Subscription.objects.filter(company_id=s.company_id).update(plan=plan, next_plan=None, updated_at=moment)
            repriced(s.company_id, moment)
            return data

        return change_subscription(request, id, "subscription.plan_changed", change, caller)


def future_instant(body: dict, name: str):
    value = body.get(name)
    if value is None:
        raise problems.invalid(name, "não deve ser nulo")
    at = parse_instant(value)
    if at is None:
        raise problems.bad_request(f"JSON inválido: o valor de '{name}' deve ser uma data e hora.")
    if at <= now():
        raise problems.invalid(name, "deve ser uma data futura")
    return at


class Trial(View):
    """A new end of the trial, in the future; a company read only that never paid goes back to it"""

    def post(self, request, id):
        caller = operator(request)
        ends = future_instant(required(body_of(request)), "trialEndsAt")

        def change(s, moment):
            if s.row.period_end is not None or s.status == "canceled":
                raise problems.conflict("not_trialing", "A empresa não está no teste grátis.")
            # The invoice of the old end goes; the job makes the one of the new end
            service.void_open(s.company_id, moment)
            s.row.trial_ends_at, s.row.updated_at = ends, moment
            s.row.save(update_fields=["trial_ends_at", "updated_at"])
            service.settle(s, moment)
            return {"trialEndsAt": instant(ends)}

        return change_subscription(request, id, "subscription.trial_extended", change, caller)


def check_money(e: Errors, field: str, value: Decimal | None, top: Decimal) -> None:
    """Positive, with 2 decimals at most, up to top"""
    if value is None:
        e.add(field, "não deve ser nulo")
    elif value <= 0:
        e.add(field, "deve ser maior que 0")
    elif value != value.quantize(Decimal("0.01")):
        e.add(field, "no máximo 2 casas decimais")
    elif value > top:
        e.add(field, f"deve ser menor que ou igual à {top:.2f}")


class Discount(View):
    """{ percent, months }: a discount on the invoices of the months that start in the next months
    (months null: all); percent null or 0 takes it away"""

    def put(self, request, id):
        caller = operator(request)
        body = required(body_of(request))
        percent, months = decimal_of(body, "percent"), int_of(body, "months")
        off = percent is None or percent == 0
        e = Errors()
        if not off:
            check_money(e, "percent", percent, Decimal(100))
            if months is not None and not 1 <= months <= 120:
                e.add("months", "deve estar entre 1 e 120, ou nulo (sempre)")
        e.check()

        def change(s, moment):
            data = {"percent": None}
            until = None
            if not off:
                data["percent"], data["months"] = scaled(percent, 2), months
                if months is not None:
                    until = service.add_months(moment, months)
            Subscription.objects.filter(company_id=s.company_id).update(
                discount_percent=None if off else percent, discount_until=until, updated_at=moment
            )
            repriced(s.company_id, moment)
            return data

        return change_subscription(request, id, "subscription.discount_changed", change, caller)


class Credits(View):
    """{ amount, reason }: a credit taken from the next invoices (the open one at once)"""

    def post(self, request, id):
        caller = operator(request)
        body = required(body_of(request))
        value, reason = decimal_of(body, "amount"), text_of(body, "reason")
        e = Errors()
        check_money(e, "amount", value, Decimal(100_000))
        check(e, "reason", reason, [NOT_BLANK, max_len(500)])
        e.check()

        def change(s, moment):
            CompanyCredit.objects.create(
                company_id=s.company_id,
                amount=value,
                reason=reason.strip(),
                account_id=caller.account_id,
                created_at=moment,
            )
            repriced(s.company_id, moment)
            return {"amount": scaled(value, 2), "reason": reason.strip()}

        return change_subscription(request, id, "credit.granted", change, caller)


# ---- the invoices of every company


class Invoices(View):
    """GET /v1/platform/invoices?q=&status=&companyId=: the newest first"""

    def get(self, request):
        operator(request)
        o = origin_of(request)
        query = service.invoices()
        q = (o.param("q") or "").strip()
        if q:
            match = Q(company_name__icontains=q) | Q(company_id=q.upper())
            if q.isdigit():
                match |= Q(number=int(q))
            query = query.filter(match)
        status = o.param("status") or ""
        if status == "overdue":
            query = query.filter(status="open", due_at__lt=now())
        elif status:
            query = query.filter(status=status)
        if o.param("companyId"):
            query = query.filter(company_id=o.param("companyId"))

        def view(rows):
            return [service.invoice_view(i) for i in rows]

        return page_of(request, query, ["-created_at", "-number"], view)


class InvoiceView(View):
    def get(self, request, id):
        operator(request)
        inv = service.load_invoice(path_id(id))
        if inv is None:
            raise problems.not_found()
        return ok(service.invoice_detail(inv))


def change_invoice(request, id: str, action: str, change, caller):
    """change on the invoice, with its subscription locked first (None for a company deleted),
    audited; answers the invoice"""
    id_ = path_id(id)
    found = Invoice.objects.filter(id=id_).values_list("company_id", flat=True).first()
    if found is None:
        raise problems.not_found()
    with transaction.atomic():
        moment = now()
        s = service.load(found, lock=True)
        inv = service.load_invoice(id_, lock=True)
        data = change(s, inv, moment) or {}
        data["number"], data["company"] = inv.number, inv.company_id
        audit(caller, action, "invoice", str(id_), data)
    return ok(service.invoice_detail(service.load_invoice(id_)))


def settled(s, moment) -> None:
    if s is not None:
        service.settle(s, moment)


class Refund(View):
    """{ amount (empty: all that is left), reason }; a payment of Mercado Pago is refunded there,
    a manual one was given back outside"""

    def post(self, request, id):
        caller = operator(request)
        body = required(body_of(request))
        wanted, reason = decimal_of(body, "amount"), text_of(body, "reason")

        def change(s, inv, moment):
            rest = service.refundable(inv)
            if inv.status != "paid" or rest <= 0:
                raise problems.conflict("invoice_not_paid", f"A fatura {inv.number} não tem valor pago a reembolsar.")
            value = rest if wanted is None else wanted
            e = Errors()
            check_money(e, "amount", value, rest)
            check(e, "reason", reason, [NOT_BLANK, max_len(500)])
            e.check()
            refund_id = None
            if inv.mp_payment_id and inv.payment_method not in (None, "manual", "credit"):
                mp = mercadopago.client()
                if mp is None:
                    raise mercadopago.unavailable()
                part = None if value == service.paid_of(inv) else value
                key = f"refund-{inv.id}-{service.amount(inv.refunded):.2f}-{value:.2f}"
                refund = mp.refund_payment(inv.mp_payment_id, part, key)
                refund_id = str(refund.get("id")) if refund.get("id") is not None else None
            service.record_refund(inv, value, reason.strip(), refund_id, caller.account_id, moment)
            return {"amount": scaled(value, 2), "reason": reason.strip()}

        return change_invoice(request, id, "invoice.refunded", change, caller)


def not_open(inv) -> problems.Problem:
    return problems.conflict("invoice_not_open", f"A fatura {inv.number} não está em aberto.")


class MarkPaid(View):
    """{ note }: the invoice paid outside Mercado Pago (manual)"""

    def post(self, request, id):
        caller = operator(request)
        body = required(body_of(request))
        note = text_of(body, "note")
        e = Errors()
        check(e, "note", note, [NOT_BLANK, max_len(500)])
        e.check()

        def change(s, inv, moment):
            if inv.status != "open":
                raise not_open(inv)
            service.mark_paid(inv, "manual", service.amount(inv.total), None, note.strip(), moment)
            settled(s, moment)
            return {"note": note.strip(), "total": service.money(inv.total)}

        return change_invoice(request, id, "invoice.marked_paid", change, caller)


class DueDate(View):
    """{ dueAt } in the future; a company read only or past due by it goes back to active (or
    trialing)"""

    def post(self, request, id):
        caller = operator(request)
        due = future_instant(required(body_of(request)), "dueAt")

        def change(s, inv, moment):
            if inv.status != "open":
                raise not_open(inv)
            before = inv.due_at
            Invoice.objects.filter(id=inv.id).update(
                due_at=due, due_soon_sent_at=None, overdue_sent_at=None, read_only_sent_at=None, updated_at=moment
            )
            settled(s, moment)
            return {"from": instant(before), "to": instant(due)}

        return change_invoice(request, id, "invoice.due_changed", change, caller)


urlpatterns = [
    path("v1/platform/auth/signin", auth.Signin.as_view()),
    path("v1/platform/auth/verify", auth.Verify.as_view()),
    path("v1/platform/auth/refresh", auth.Refresh.as_view()),
    path("v1/platform/auth/signout", auth.Signout.as_view()),
    path("v1/platform/auth/me", auth.Me.as_view()),
    path("v1/platform/auth/password", auth.Password.as_view()),
    path("v1/platform/companies", Companies.as_view()),
    path("v1/platform/companies/<str:id>", CompanyView.as_view()),
    path("v1/platform/companies/<str:id>/block", BlockCompany.as_view()),
    path("v1/platform/companies/<str:id>/unblock", UnblockCompany.as_view()),
    path("v1/platform/companies/<str:id>/subscription/plan", CompanyPlan.as_view()),
    path("v1/platform/companies/<str:id>/subscription/trial", Trial.as_view()),
    path("v1/platform/companies/<str:id>/subscription/discount", Discount.as_view()),
    path("v1/platform/companies/<str:id>/credits", Credits.as_view()),
    path("v1/platform/users", Users.as_view()),
    path("v1/platform/users/<str:id>", UserView.as_view()),
    path("v1/platform/users/<str:id>/block", BlockUser.as_view()),
    path("v1/platform/users/<str:id>/unblock", UnblockUser.as_view()),
    path("v1/platform/users/<str:id>/signout", SignoutUser.as_view()),
    path("v1/platform/accounts", Accounts.as_view()),
    path("v1/platform/accounts/<str:id>", AccountView.as_view()),
    path("v1/platform/accounts/<str:id>/block", BlockAccount.as_view()),
    path("v1/platform/accounts/<str:id>/unblock", UnblockAccount.as_view()),
    path("v1/platform/accounts/<str:id>/reset-mfa", ResetMFA.as_view()),
    path("v1/platform/audit", Audit.as_view()),
    path("v1/platform/plans", Plans.as_view()),
    path("v1/platform/plans/<str:id>", PlanView.as_view()),
    path("v1/platform/invoices", Invoices.as_view()),
    path("v1/platform/invoices/<str:id>", InvoiceView.as_view()),
    path("v1/platform/invoices/<str:id>/refund", Refund.as_view()),
    path("v1/platform/invoices/<str:id>/mark-paid", MarkPaid.as_view()),
    path("v1/platform/invoices/<str:id>/due-date", DueDate.as_view()),
]
