"""
The sign-up, the sessions and the profile (docs/02 §5), /v1/auth/*, with the statuses, codes and
messages of the Go API. The passwords are allauth's (its authentication backend, Django's
hashers); the reset key is allauth's (its token generator); the tokens are the API's: an RS256
access token of 15 minutes and an opaque refresh token that rotates, its reuse ending the session.
"""

from __future__ import annotations

from datetime import timedelta

from allauth.account.forms import default_token_generator
from allauth.account.models import EmailAddress
from allauth.account.utils import url_str_to_user_pk, user_pk_to_url_str
from django.conf import settings
from django.contrib.auth import authenticate as django_authenticate
from django.db import transaction
from django.db.models import Min, OuterRef, Subquery

from accounts import memberships, seed
from accounts.models import Company, Membership, RefreshToken, User
from accounts.passwords import policy_errors
from core import access, mail, problems
from core.audit import Tx, now
from core.http import body_of, bool_of, no_content, ok, required, text_of
from core.ids import new_id, path_id
from core.images import thumbnail_url
from core.images import url as image_url
from core.resources import View
from core.spec import EMAIL, NOT_BLANK, NOT_NULL, Errors, check, max_len
from core.text import is_valid_cnpj, normalize_cnpj

MAX_FAILED_LOGINS = 5
TERMS_VERSION = "1"
TAX_REGIMES = ("mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real")


def inactive() -> problems.Problem:
    return problems.forbidden(access.INACTIVE, "O acesso a esta empresa está suspenso.")


def company_blocked() -> problems.Problem:
    return problems.forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.")


def invalid_credentials() -> problems.Problem:
    return problems.unauthorized("invalid_credentials", "E-mail ou senha inválidos.")


def invalid_refresh() -> problems.Problem:
    return problems.unauthorized("token_invalid", "Sessão inválida. Entre de novo.")


def normalize_email(text: str) -> str:
    return text.strip().lower()


def client_of(request) -> tuple[str | None, str | None]:
    """The IP (CF-Connecting-IP behind Cloudflare) and the user agent of the request"""
    ip = (
        request.headers.get("CF-Connecting-IP")
        or request.headers.get("X-Forwarded-For", "").split(",")[0].strip()
        or request.META.get("REMOTE_ADDR")
    )
    agent = request.headers.get("User-Agent") or None
    return (ip[:45] if ip else None), (agent[:500] if agent else None)


# ---- the views of the user and the company


def mfa_on(user_id) -> bool:
    """Whether the second factor of the user is on (accounts.mfa)"""
    from allauth.mfa.models import Authenticator

    row = Authenticator.objects.filter(user_id=user_id, type=Authenticator.Type.TOTP).first()
    return row is not None and bool(row.data.get("enabled_at"))


def user_view(user: User) -> dict:
    return {
        "id": str(user.id),
        "name": user.name,
        "email": user.email,
        "phone": user.phone,
        "locale": user.locale,
        "avatarUrl": image_url(user.avatar_path),
        "avatarThumbUrl": thumbnail_url(user.avatar_path),
        "mfaEnabled": mfa_on(user.id),
    }


def company_view(company: Company) -> dict:
    return {
        "id": company.id,
        "cnpj": company.id,
        "legalName": company.legal_name,
        "tradeName": company.trade_name,
        "logoUrl": image_url(company.logo_path),
        "logoThumbUrl": thumbnail_url(company.logo_path),
    }


def active_companies(user_id) -> list[dict]:
    """The companies where the user is an active member, by trade name"""
    rows = (
        Membership.objects.filter(user_id=user_id, status="active", tenant__status="active")
        .select_related("tenant")
        .prefetch_related("roles")
        .order_by("tenant__trade_name", "tenant_id")
    )
    return [
        {
            "tenantId": m.tenant_id,
            "cnpj": m.tenant_id,
            "tradeName": m.tenant.trade_name,
            "roles": sorted(r.code for r in m.roles.all()),
        }
        for m in rows
    ]


def check_not_blocked(user: User) -> None:
    if user.blocked_at is not None:
        raise problems.forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.")


def issue(user: User, company_id: str, family=None, client=(None, None)) -> tuple[dict, RefreshToken]:
    """The tokens of the user in the company (in the transaction of the caller); family None
    starts a new session"""
    membership = Membership.objects.filter(user=user, tenant_id=company_id, status="active").first()
    if membership is None:
        raise inactive()
    company = Company.objects.filter(id=company_id).first()
    if company is None or company.status == "cancelled":
        raise inactive()
    if company.status == "suspended":
        raise company_blocked()
    check_not_blocked(user)
    grants = access.read_access(company_id, membership.id)
    if not grants.active:
        raise inactive()
    moment = now()
    refresh = access.opaque_token()
    session = family or new_id()
    refresh_expires = moment + timedelta(days=settings.REFRESH_TOKEN_TTL_DAYS)
    ip, agent = client
    row = RefreshToken.objects.create(
        id=new_id(),
        user=user,
        company_id=company_id,
        family_id=session,
        token_hash=access.opaque_hash(refresh),
        expires_at=refresh_expires,
        user_agent=agent,
        ip=ip,
        created_at=moment,
    )
    User.objects.filter(id=user.id).update(last_tenant_id=company_id)
    # Any access cancels the countdown of the retention
    Company.objects.filter(id=company_id).update(
        last_access_at=moment, inactivity_warnings=0, inactivity_warned_at=None
    )
    access_expires = moment + timedelta(seconds=settings.JWT_ACCESS_TTL_SECONDS)
    token = access.issue_token(
        user.id, user.email, grants.roles, company_id, membership.id, session, moment, access_expires
    )
    response = {
        "accessToken": token,
        "accessTokenExpiresAt": access_expires,
        "refreshToken": refresh,
        "refreshTokenExpiresAt": refresh_expires,
        "user": user_view(user),
        "company": company_view(company),
        "roles": grants.roles,
        "permissions": grants.visible_permissions(),
        "companies": active_companies(user.id),
    }
    return response, row


def revoke_family(family) -> None:
    RefreshToken.objects.filter(family_id=family, revoked_at__isnull=True).update(revoked_at=now())


def revoke_user(user_id, kept=None) -> None:
    """Every session of the user, but the one kept"""
    query = RefreshToken.objects.filter(user_id=user_id, revoked_at__isnull=True)
    if kept is not None:
        query = query.exclude(family_id=kept)
    query.update(revoked_at=now())


def _text(body: dict, name: str, prefix: str = ""):
    return text_of(body, name, prefix)


def _object(body: dict, name: str, prefix: str = "") -> dict | None:
    value = body.get(name)
    if value is None:
        return None
    if not isinstance(value, dict):
        raise problems.bad_request(f"JSON inválido: o valor de '{prefix}{name}' deve ser um objeto.")
    return value


# ---- sign-up and sign-in


class Signup(View):
    """POST /v1/auth/signup: a new company and its owner, signed in (201 with the tokens)"""

    openapi_request, openapi_response, openapi_created = "SignUpRequest", "AuthResponse", True

    def post(self, request):
        body = required(body_of(request))
        user_body = _object(body, "user")
        company_body = _object(body, "company")
        e = Errors()
        if user_body is None:
            e.add("user", "não deve ser nulo")
            u = {}
        else:
            u = {k: _text(user_body, k, "user.") for k in ("name", "email", "password", "phone")}
            u["acceptTerms"] = bool_of(user_body, "acceptTerms", "user.")
            check(e, "user.name", u["name"], [NOT_BLANK, max_len(255)])
            check(e, "user.email", u["email"], [NOT_BLANK, EMAIL, max_len(255)])
            check(e, "user.password", u["password"], [NOT_NULL])
            check(e, "user.phone", u["phone"], [max_len(30)])
        address = {}
        if company_body is None:
            e.add("company", "não deve ser nulo")
            c = {}
        else:
            names = ("cnpj", "legalName", "tradeName", "taxRegime", "stateRegistration", "email", "phone")
            c = {k: _text(company_body, k, "company.") for k in names}
            check(e, "company.cnpj", c["cnpj"], [NOT_BLANK])
            check(e, "company.legalName", c["legalName"], [NOT_BLANK, max_len(255)])
            check(e, "company.tradeName", c["tradeName"], [NOT_BLANK, max_len(255)])
            check(e, "company.stateRegistration", c["stateRegistration"], [max_len(255)])
            check(e, "company.email", c["email"], [EMAIL, max_len(255)])
            check(e, "company.phone", c["phone"], [max_len(30)])
            address_body = _object(company_body, "address", "company.")
            if address_body is not None:
                sizes = {
                    "zipCode": 8,
                    "street": 255,
                    "number": 255,
                    "complement": 255,
                    "district": 255,
                    "city": 255,
                    "cityIbgeCode": 7,
                    "state": 2,
                }
                for name, size in sizes.items():
                    address[name] = _text(address_body, name, "company.address.")
                    check(e, f"company.address.{name}", address[name], [max_len(size)])
        e.check()
        cnpj = normalize_cnpj(c["cnpj"] or "")
        email = normalize_email(u["email"])
        errs = Errors()
        if not is_valid_cnpj(cnpj):
            errs.add("company.cnpj", "CNPJ inválido.")
        if not u["acceptTerms"]:
            errs.add("user.acceptTerms", "É preciso aceitar os termos de uso.")
        for message in policy_errors(u["password"], email):
            errs.add("user.password", message)
        tax_regime = c["taxRegime"] or "simples_nacional"
        if tax_regime not in TAX_REGIMES:
            errs.add("company.taxRegime", "Regime tributário inválido.")
        errs.check()
        if Company.objects.filter(id=cnpj).exists():
            raise problems.conflict("company_already_registered", "Empresa já cadastrada.")
        if User.objects.filter(email=email).exists():
            raise problems.conflict("email_already_registered", "E-mail já cadastrado.")
        user_id = new_id()
        with Tx(cnpj, None) as tx:
            company = Company.objects.create(
                id=cnpj,
                created_at=tx.now,
                updated_at=tx.now,
                legal_name=c["legalName"],
                trade_name=c["tradeName"],
                tax_regime=tax_regime,
                state_registration=c["stateRegistration"],
                email=normalize_email(c["email"]) if c["email"] is not None else None,
                phone=c["phone"],
                zip_code=address.get("zipCode"),
                street=address.get("street"),
                number=address.get("number"),
                complement=address.get("complement"),
                district=address.get("district"),
                city=address.get("city"),
                city_ibge_code=address.get("cityIbgeCode"),
                state=address.get("state"),
                terms_version=TERMS_VERSION,
                last_access_at=tx.now,
            )
            user = User(
                id=user_id,
                created_at=tx.now,
                updated_at=tx.now,
                name=u["name"],
                email=email,
                phone=u["phone"],
                terms_accepted_at=tx.now,
            )
            user.set_password(u["password"])
            user.save(force_insert=True)
            EmailAddress.objects.create(user=user, email=email, primary=True, verified=False)
            # The seed of the company, without history
            tx.auditing = False
            owner = seed.seed(tx, company)
            tx.auditing = True
            memberships.create(tx, user, [owner], [], owner=True)
            from billing.service import start as subscribe

            subscribe(company, tx.now)
            mail.enqueue(
                email,
                "welcome",
                {"name": u["name"], "company": c["tradeName"], "link": settings.WEB_URL},
            )
        with transaction.atomic():
            response, _ = issue(user, cnpj, None, client_of(request))
        return ok_status(response, 201)


def ok_status(value, status):
    from core.http import json_response

    return json_response(value, status)


def choose_company(user: User, tenant: str | None) -> str:
    """The asked company, else the last one used, else the first by trade name (docs/02 §5.4)"""
    ids = [c["tenantId"] for c in active_companies(user.id)]
    if not ids:
        blocked = Membership.objects.filter(user=user, status="active", tenant__status="suspended").exists()
        if blocked:
            raise company_blocked()
        raise problems.forbidden(access.INACTIVE, "Este usuário não tem acesso a nenhuma empresa ativa.")
    if tenant is not None:
        if tenant in ids:
            return tenant
        raise inactive()
    if user.last_tenant_id in ids:
        return user.last_tenant_id
    return ids[0]


class Signin(View):
    """
    POST /v1/auth/signin: the e-mail and password give the tokens of a new session. An unknown
    e-mail takes as long as a wrong password (allauth's backend hashes anyway), and both answer
    invalid_credentials. Five wrong passwords in a row lock the account for 15 minutes.
    """

    openapi_request, openapi_response = "SignInRequest", "SignInResult"

    def post(self, request):
        body = required(body_of(request))
        email_text, password = _text(body, "email"), _text(body, "password")
        tenant = _text(body, "tenantId")
        e = Errors()
        check(e, "email", email_text, [NOT_BLANK])
        check(e, "password", password, [NOT_BLANK])
        e.check()
        email = normalize_email(email_text)
        moment = now()
        found = User.objects.filter(email=email).first()
        if found is None:
            django_authenticate(request._request, email=email, password=password)
            raise invalid_credentials()
        if found.locked_until is not None and found.locked_until > moment:
            raise problems.unauthorized(
                "account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."
            )
        matched = django_authenticate(request._request, email=email, password=password)
        with transaction.atomic():
            user = User.objects.select_for_update().get(id=found.id)
            if matched is None:
                count, locked = user.failed_login_count + 1, user.locked_until
                if count >= MAX_FAILED_LOGINS:
                    count, locked = 0, moment + timedelta(minutes=15)
                User.objects.filter(id=user.id).update(failed_login_count=count, locked_until=locked)
        if matched is None:
            raise invalid_credentials()
        if mfa_on(found.id):
            # With the second factor, the password gives a challenge (accounts.mfa). The count of
            # failures is kept: it counts the wrong codes too, which the right password must not clear
            from accounts.mfa import challenge

            check_not_blocked(found)
            return ok(challenge(found.id, tenant))
        with transaction.atomic():
            user = User.objects.select_for_update().get(id=found.id)
            User.objects.filter(id=user.id).update(last_login=moment, failed_login_count=0, locked_until=None)
            # A blocked account learns it only with the right password
            check_not_blocked(user)
            company = choose_company(user, tenant)
            response, _ = issue(user, company, None, client_of(request))
        return ok(response)


class Refresh(View):
    """
    POST /v1/auth/refresh: a refresh token for new tokens of the same session. Each is used once;
    a revoked one used again means two clients hold the session, so the whole family is revoked.
    """

    openapi_request, openapi_response = "RefreshRequest", "AuthResponse"

    def post(self, request):
        body = required(body_of(request))
        token_text = _text(body, "refreshToken")
        e = Errors()
        check(e, "refreshToken", token_text, [NOT_BLANK])
        e.check()
        with transaction.atomic():
            token = RefreshToken.objects.select_for_update().filter(token_hash=access.opaque_hash(token_text)).first()
            if token is None:
                raise invalid_refresh()
            if token.revoked_at is not None:
                revoke_family(token.family_id)
                reused = True
            else:
                reused = False
        if reused:
            raise invalid_refresh()
        if token.expires_at <= now():
            raise problems.unauthorized("token_expired", "Sessão expirada. Entre de novo.")
        with transaction.atomic():
            RefreshToken.objects.filter(id=token.id).update(revoked_at=now())
            user = User.objects.get(id=token.user_id)
            response, next_row = issue(user, token.company_id, token.family_id, client_of(request))
            RefreshToken.objects.filter(id=token.id).update(replaced_by=next_row.id)
        return ok(response)


class Signout(View):
    """POST /v1/auth/signout: ends the session of the token, or of the refresh token given, or all"""

    def post(self, request):
        caller = access.authenticate(request)
        body = body_of(request)
        body = body if isinstance(body, dict) else {}
        refresh_text = _text(body, "refreshToken")
        all_devices = bool_of(body, "allDevices")
        with transaction.atomic():
            if all_devices:
                revoke_user(caller.user_id)
            else:
                family = caller.session_id
                if refresh_text is not None:
                    found = RefreshToken.objects.filter(token_hash=access.opaque_hash(refresh_text)).first()
                    if found is not None and found.user_id == caller.user_id:
                        family = found.family_id
                if family is not None:
                    revoke_family(family)
        return no_content()


class Sessions(View):
    """GET /v1/auth/sessions: the live sessions of the user, in every company"""

    def get(self, request):
        caller = access.authenticate(request)
        started = (
            RefreshToken.objects.filter(user_id=OuterRef("user_id"), family_id=OuterRef("family_id"))
            .values("family_id")
            .annotate(first=Min("created_at"))
            .values("first")
        )
        rows = (
            RefreshToken.objects.filter(user_id=caller.user_id, revoked_at__isnull=True, expires_at__gt=now())
            .select_related("company")
            .annotate(started_at=Subquery(started))
            .order_by("-created_at")
        )
        return ok(
            [
                {
                    "familyId": str(r.family_id),
                    "companyId": r.company_id,
                    "companyName": r.company.trade_name if r.company else None,
                    "startedAt": r.started_at,
                    "lastUsedAt": r.created_at,
                    "expiresAt": r.expires_at,
                    "userAgent": r.user_agent,
                    "ip": r.ip,
                    "current": caller.session_id == r.family_id,
                }
                for r in rows
            ]
        )


class EndSession(View):
    """DELETE /v1/auth/sessions/{familyId}: 404 for a session of someone else, or one ended"""

    def delete(self, request, family_id):
        caller = access.authenticate(request)
        family = path_id(family_id)
        with transaction.atomic():
            live = RefreshToken.objects.filter(
                user_id=caller.user_id, family_id=family, revoked_at__isnull=True
            ).exists()
            if not live:
                raise problems.not_found()
            revoke_family(family)
        return no_content()


class SwitchTenant(View):
    """POST /v1/auth/switch-tenant: the tokens of a new session in another company of the user"""

    openapi_request, openapi_response = "SwitchTenantRequest", "AuthResponse"

    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        tenant = _text(body, "tenantId")
        e = Errors()
        check(e, "tenantId", tenant, [NOT_BLANK])
        e.check()
        import re

        if not re.fullmatch(r"[0-9A-Z]{12}[0-9]{2}", tenant):
            raise inactive()
        with transaction.atomic():
            user = User.objects.get(id=caller.user_id)
            response, _ = issue(user, tenant, None, client_of(request))
            if caller.session_id is not None:
                revoke_family(caller.session_id)
        return ok(response)


# ---- passwords


def check_policy(field: str, password: str, email: str) -> None:
    errors = policy_errors(password, email)
    if errors:
        raise problems.validation({field: errors})


class ChangePassword(View):
    """POST /v1/auth/change-password: the other sessions end; this one stays signed in"""

    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        current, new = _text(body, "currentPassword"), _text(body, "newPassword")
        e = Errors()
        check(e, "currentPassword", current, [NOT_NULL])
        check(e, "newPassword", new, [NOT_NULL])
        e.check()
        with transaction.atomic():
            user = User.objects.select_for_update().get(id=caller.user_id)
            if not user.check_password(current):
                raise problems.invalid("currentPassword", "Senha atual incorreta.")
            check_policy("newPassword", new, user.email)
            user.set_password(new)
            user.password_changed_at = user.updated_at = now()
            user.save(update_fields=["password", "password_changed_at", "updated_at"])
            revoke_user(user.id, caller.session_id)
        return no_content()


def reset_key(user: User) -> str:
    """allauth's password reset key: the user and a token that a new password invalidates"""
    return f"{user_pk_to_url_str(user)}-{default_token_generator.make_token(user)}"


def user_of_key(key: str) -> User | None:
    uid, _, token = key.partition("-")
    try:
        user = User.objects.get(pk=url_str_to_user_pk(uid))
    except ValueError, User.DoesNotExist, Exception:
        return None
    return user if default_token_generator.check_token(user, token) else None


class RecoverPassword(View):
    """POST /v1/auth/recover-password: always 202, so the answer does not tell whether the e-mail has an account"""

    def post(self, request):
        body = required(body_of(request))
        email_text = _text(body, "email")
        e = Errors()
        check(e, "email", email_text, [NOT_BLANK, EMAIL])
        e.check()
        user = User.objects.filter(email=normalize_email(email_text)).first()
        if user is not None:
            with transaction.atomic():
                mail.enqueue(
                    user.email,
                    "reset_password",
                    {
                        "name": user.name,
                        "link": f"{settings.WEB_URL}/auth/change-password?token={reset_key(user)}",
                        "minutes": str(settings.PASSWORD_RESET_TTL_MINUTES),
                    },
                )
        from django.http import HttpResponse

        return HttpResponse(status=202)


class ResetPassword(View):
    """POST /v1/auth/reset-password: ends every session; whoever had the old password is signed out"""

    def post(self, request):
        body = required(body_of(request))
        token, new = _text(body, "token"), _text(body, "newPassword")
        e = Errors()
        check(e, "token", token, [NOT_BLANK])
        check(e, "newPassword", new, [NOT_NULL])
        e.check()
        user = user_of_key(token)
        if user is None:
            raise problems.invalid("token", "Link inválido ou expirado.")
        check_policy("newPassword", new, user.email)
        with transaction.atomic():
            user.set_password(new)
            user.password_changed_at = user.updated_at = now()
            user.failed_login_count, user.locked_until = 0, None
            user.save(
                update_fields=["password", "password_changed_at", "updated_at", "failed_login_count", "locked_until"]
            )
            revoke_user(user.id)
        return no_content()


# ---- profile


def me_response(caller) -> dict:
    company = caller.company()
    if caller.membership_id is None:
        raise problems.unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
    grants = caller.access
    user = User.objects.get(id=caller.user_id)
    row = Company.objects.filter(id=company).first()
    if row is None:
        raise inactive()
    return {
        "user": user_view(user),
        "company": company_view(row),
        "roles": grants.roles,
        "permissions": grants.visible_permissions(),
        "stores": [str(s) for s in grants.store_ids],
        "companies": active_companies(caller.user_id),
    }


class Me(View):
    def get(self, request):
        return ok(me_response(access.authenticate(request)))

    def put(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        name, phone, locale = _text(body, "name"), _text(body, "phone"), _text(body, "locale")
        e = Errors()
        check(e, "name", name, [NOT_BLANK, max_len(255)])
        check(e, "phone", phone, [max_len(30)])
        check(e, "locale", locale, [max_len(10)])
        e.check()
        fields = {"name": name, "phone": phone, "updated_at": now()}
        if locale is not None:
            fields["locale"] = locale
        User.objects.filter(id=caller.user_id).update(**fields)
        return ok(me_response(caller))
