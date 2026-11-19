"""
The sign-in of a platform account (docs/10 §3.1), in two steps:

  1. POST /auth/signin with e-mail and password answers a challenge (a token of 5 minutes) and the
     step left: "totp" (the code of the app) or, while the account has no second factor yet,
     "setup", with a new secret and its otpauth:// URL for the QR code.
  2. POST /auth/verify with the challenge and the code answers the tokens of the session; on
     "setup" the code proves the app holds the secret, which is then turned on.

The second factor is allauth.mfa's Authenticator (TOTP), its secret encrypted by allauth's adapter;
its data also keeps the last step used (a code is taken once) and when it was turned on. Five wrong
passwords or codes in a row lock the account for 15 minutes. The refresh tokens rotate as the
companies' do; a session lasts 12 hours at most.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import timedelta
from urllib.parse import quote, urlencode
from uuid import UUID

from allauth.mfa.models import Authenticator
from allauth.mfa.totp.internal.auth import format_hotp_value, generate_totp_secret, hotp_value
from allauth.mfa.utils import decrypt, encrypt
from django.contrib.auth.hashers import make_password
from django.contrib.auth.models import Group
from django.db import transaction
from django.db.models import Exists, OuterRef

from accounts.models import User
from accounts.passwords import policy_errors
from accounts.views import client_of, normalize_email
from core import access, problems
from core.audit import now
from core.http import body_of, no_content, ok, required, text_of
from core.ids import new_id
from core.json import instant
from core.resources import View
from core.spec import NOT_BLANK, NOT_NULL, Errors, check
from operators.models import PlatformAudit, PlatformSession

MAX_FAILED = 5
CHALLENGE_TTL = timedelta(minutes=5)
REFRESH_TTL = timedelta(hours=12)
TOTP_ISSUER = "Decisão"
TOTP_PERIOD = 30
LOCKED = "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."
GROUPS = {"operator": "platform:operator", "partner": "platform:partner"}


# ---- the accounts


def role_of(user: User) -> str | None:
    names = set(user.groups.values_list("name", flat=True))
    for role, group in GROUPS.items():
        if group in names:
            return role
    return None


def accounts():
    """The platform accounts: the staff in a platform group"""
    member = User.groups.through.objects.filter(user_id=OuterRef("pk"), group__name__in=GROUPS.values())
    return User.objects.filter(Exists(member), is_staff=True)


def totp_of(user_id, lock: bool = False) -> Authenticator | None:
    query = Authenticator.objects.filter(user_id=user_id, type=Authenticator.Type.TOTP)
    if lock:
        query = query.select_for_update()
    return query.first()


def mfa_enabled(totp: Authenticator | None) -> bool:
    return totp is not None and bool(totp.data.get("enabled_at"))


def account_view(user: User) -> dict:
    return {
        "id": str(user.id),
        "email": user.email,
        "name": user.name,
        "role": role_of(user),
        "status": "blocked" if user.blocked_at else "active",
        "partnerId": None,
        "mfaEnabled": mfa_enabled(totp_of(user.id)),
        "lastLoginAt": instant(user.last_login) if user.last_login else None,
        "createdAt": instant(user.created_at) if user.created_at else None,
    }


def create_account(caller, email: str, name: str, password: str, role: str = "operator") -> User:
    """A platform account (the command create_operator makes the first operator with it)"""
    if User.objects.filter(email=email).exists():
        raise problems.conflict("email_already_registered", "E-mail já cadastrado.")
    moment = now()
    user = User(
        id=new_id(),
        email=email,
        name=name,
        is_staff=True,
        created_at=moment,
        created_by=caller.account_id if caller else None,
    )
    user.set_password(password)
    user.save(force_insert=True)
    group, _ = Group.objects.get_or_create(name=GROUPS[role])
    user.groups.add(group)
    audit(caller, "account.created", "account", str(user.id), {"email": email, "role": role})
    return user


# ---- the caller


@dataclass
class PlatformCaller:
    account_id: UUID
    email: str
    role: str
    session_id: UUID
    ip: str | None

    def operator(self) -> PlatformCaller:
        if self.role != "operator":
            raise problems.forbidden("forbidden", "Só para operadores da plataforma.")
        return self


def authenticate(request) -> PlatformCaller:
    """The platform account of the request. Every request reads the account and its session again
    (few people use the platform): a blocked account, or a session signed out, stops at once."""
    token = access.bearer(request)
    if not token:
        raise problems.unauthorized()
    claims, code = access.validate_platform(token, False)
    if claims is None:
        raise problems.unauthorized(code, "Token de acesso inválido ou expirado.")
    user = accounts().filter(id=claims.account_id).first()
    live = PlatformSession.objects.filter(
        family_id=claims.session_id, account_id=claims.account_id, revoked_at__isnull=True, expires_at__gt=now()
    ).exists()
    if user is None or not live:
        raise problems.unauthorized("token_invalid", "Sessão encerrada. Entre de novo.")
    if user.blocked_at is not None:
        raise problems.forbidden("account_blocked", "Esta conta está bloqueada.")
    ip, _ = client_of(request)
    return PlatformCaller(user.id, claims.email, role_of(user) or claims.role, claims.session_id, ip)


def operator(request) -> PlatformCaller:
    return authenticate(request).operator()


def audit(caller, action: str, target_type: str = "", target_id: str = "", data: dict | None = None) -> None:
    """An action of a platform account, in the transaction of the change"""
    PlatformAudit.objects.create(
        account_id=caller.account_id if caller else None,
        action=action,
        target_type=target_type or None,
        target_id=target_id or None,
        data=data or {},
        ip=caller.ip if caller else None,
        created_at=now(),
    )


# ---- TOTP


def totp_url(account: str, secret: str) -> str:
    label = quote(f"{TOTP_ISSUER}:{account}", safe="")
    query = urlencode(
        sorted({"secret": secret, "issuer": TOTP_ISSUER, "algorithm": "SHA1", "digits": "6", "period": "30"}.items())
    )
    return f"otpauth://totp/{label}?{query}"


def totp_code(secret: str, step: int) -> str:
    return format_hotp_value(hotp_value(secret, step))


def step_of(moment) -> int:
    return int(moment.timestamp()) // TOTP_PERIOD


def check_totp(secret: str, code: str, moment, last: int) -> int | None:
    """The step of the code when valid at the moment (one step around it) and after last"""
    code = code.strip()
    if len(code) != 6 or not code.isdigit():
        return None
    current = step_of(moment)
    for step in (current, current - 1, current + 1):
        if step > last and totp_code(secret, step) == code:
            return step
    return None


# ---- the sign-in


def invalid_credentials() -> problems.Problem:
    return problems.unauthorized("invalid_credentials", "E-mail ou senha inválidos.")


def blocked() -> problems.Problem:
    return problems.forbidden("account_blocked", "Esta conta está bloqueada.")


def fail(user: User, moment) -> None:
    """A wrong password or code, locking the account at MAX_FAILED (committed before answering)"""
    count, locked = user.failed_login_count + 1, user.locked_until
    if count >= MAX_FAILED:
        count, locked = 0, moment + timedelta(minutes=15)
    User.objects.filter(id=user.id).update(failed_login_count=count, locked_until=locked)


def texts(body, *names) -> list:
    body = required(body)
    values = [text_of(body, n) for n in names]
    e = Errors()
    for name, value in zip(names, values, strict=True):
        check(e, name, value, [NOT_BLANK])
    e.check()
    return values


class Signin(View):
    def post(self, request):
        email, password = texts(body_of(request), "email", "password")
        failure = None
        with transaction.atomic():
            moment = now()
            user = accounts().select_for_update(of=("self",)).filter(email=normalize_email(email)).first()
            if user is None:
                make_password(password)  # as long as a wrong password
                raise invalid_credentials()
            if user.locked_until is not None and user.locked_until > moment:
                raise problems.unauthorized("account_locked", LOCKED)
            if not user.check_password(password):
                fail(user, moment)
                failure = invalid_credentials()
            elif user.blocked_at is not None:
                raise blocked()
            else:
                response = {}
                step = "totp"
                totp = totp_of(user.id, lock=True)
                if not mfa_enabled(totp):
                    # A new secret at each try of the setup: the challenge's is the one confirmed
                    step = "setup"
                    secret = generate_totp_secret()
                    data = {"secret": encrypt(secret), "last_step": 0, "enabled_at": None}
                    if totp is None:
                        Authenticator.objects.create(user=user, type=Authenticator.Type.TOTP, data=data)
                    else:
                        totp.data = data
                        totp.save(update_fields=["data"])
                    response = {"secret": secret, "otpauthUrl": totp_url(user.email, secret)}
                expires = moment + CHALLENGE_TTL
                challenge = access.issue_platform(user.id, user.email, role_of(user), new_id(), True, moment, expires)
                response |= {"step": step, "challenge": challenge, "challengeExpiresAt": instant(expires)}
        if failure is not None:
            raise failure
        return ok(response)


def issue(request, user: User, family, moment) -> dict:
    """Starts (or continues, family) a session: its refresh token row and the tokens"""
    refresh = access.opaque_token()
    refresh_expires = moment + REFRESH_TTL
    ip, agent = client_of(request)
    PlatformSession.objects.create(
        account=user,
        family_id=family,
        token_hash=access.opaque_hash(refresh),
        expires_at=refresh_expires,
        user_agent=agent,
        ip=ip,
        created_at=moment,
    )
    from django.conf import settings

    access_expires = moment + timedelta(seconds=settings.JWT_ACCESS_TTL_SECONDS)
    token = access.issue_platform(user.id, user.email, role_of(user), family, False, moment, access_expires)
    return {
        "accessToken": token,
        "accessTokenExpiresAt": instant(access_expires),
        "refreshToken": refresh,
        "refreshTokenExpiresAt": instant(refresh_expires),
        "account": account_view(user),
    }


class Verify(View):
    def post(self, request):
        challenge, code = texts(body_of(request), "challenge", "code")
        claims, reason = access.validate_platform(challenge, True)
        if claims is None:
            raise problems.unauthorized(reason, "O tempo para o código acabou. Entre de novo.")
        failure = None
        with transaction.atomic():
            moment = now()
            user = accounts().select_for_update(of=("self",)).filter(id=claims.account_id).first()
            totp = totp_of(claims.account_id, lock=True) if user else None
            if user is None or totp is None:
                raise problems.unauthorized("token_invalid", "Entre de novo.")
            if user.locked_until is not None and user.locked_until > moment:
                raise problems.unauthorized("account_locked", LOCKED)
            if user.blocked_at is not None:
                raise blocked()
            step = check_totp(decrypt(totp.data["secret"]), code.replace(" ", ""), moment, totp.data["last_step"])
            if step is None:
                fail(user, moment)
                failure = problems.unauthorized(
                    "invalid_code", "Código inválido. Confira o horário do celular e tente o próximo."
                )
            else:
                setup = not mfa_enabled(totp)
                totp.data = totp.data | {
                    "last_step": step,
                    "enabled_at": totp.data.get("enabled_at") or instant(moment),
                }
                totp.last_used_at = moment
                totp.save(update_fields=["data", "last_used_at"])
                User.objects.filter(id=user.id).update(failed_login_count=0, locked_until=None, last_login=moment)
                user.refresh_from_db()
                ip, _ = client_of(request)
                caller = PlatformCaller(user.id, user.email, role_of(user), new_id(), ip)
                if setup:
                    audit(caller, "mfa.enabled", "account", str(user.id))
                audit(caller, "signin", "account", str(user.id))
                response = issue(request, user, new_id(), moment)
        if failure is not None:
            raise failure
        return ok(response)


def invalid_refresh() -> problems.Problem:
    return problems.unauthorized("token_invalid", "Sessão inválida. Entre de novo.")


class Refresh(View):
    def post(self, request):
        (token,) = texts(body_of(request), "refreshToken")
        reused = False
        with transaction.atomic():
            moment = now()
            row = PlatformSession.objects.select_for_update().filter(token_hash=access.opaque_hash(token)).first()
            if row is None:
                raise invalid_refresh()
            if row.revoked_at is not None:
                # Used again: someone else holds this session too; it ends for both
                PlatformSession.objects.filter(family_id=row.family_id, revoked_at__isnull=True).update(
                    revoked_at=moment
                )
                reused = True
            else:
                if row.expires_at <= moment:
                    raise invalid_refresh()
                user = accounts().filter(id=row.account_id).first()
                if user is None or user.blocked_at is not None:
                    raise invalid_refresh()
                PlatformSession.objects.filter(id=row.id).update(revoked_at=moment)
                response = issue(request, user, row.family_id, moment)
        if reused:
            raise invalid_refresh()
        return ok(response)


class Signout(View):
    """The session of the refresh token ends"""

    def post(self, request):
        (token,) = texts(body_of(request), "refreshToken")
        family = (
            PlatformSession.objects.filter(token_hash=access.opaque_hash(token))
            .values_list("family_id", flat=True)
            .first()
        )
        if family is not None:
            PlatformSession.objects.filter(family_id=family, revoked_at__isnull=True).update(revoked_at=now())
        return no_content()


class Me(View):
    def get(self, request):
        caller = authenticate(request)
        user = accounts().filter(id=caller.account_id).first()
        if user is None:
            raise problems.unauthorized("token_invalid", "Entre de novo.")
        return ok(account_view(user))


class Password(View):
    """PUT /v1/platform/auth/password: the other sessions of the account end"""

    def put(self, request):
        caller = authenticate(request)
        body = required(body_of(request))
        current, new = text_of(body, "currentPassword"), text_of(body, "newPassword")
        e = Errors()
        check(e, "currentPassword", current, [NOT_BLANK])
        check(e, "newPassword", new, [NOT_NULL])
        e.check()
        for message in policy_errors(new, caller.email):
            e.add("newPassword", message)
        e.check()
        with transaction.atomic():
            moment = now()
            user = accounts().select_for_update(of=("self",)).filter(id=caller.account_id).first()
            if user is None or not user.check_password(current):
                raise problems.invalid("currentPassword", "Senha atual incorreta.")
            user.set_password(new)
            user.updated_at = moment
            user.save(update_fields=["password", "updated_at"])
            PlatformSession.objects.filter(account_id=user.id, revoked_at__isnull=True).exclude(
                family_id=caller.session_id
            ).update(revoked_at=moment)
            audit(caller, "password.changed", "account", str(user.id))
        return no_content()
