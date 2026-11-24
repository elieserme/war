"""
Who makes a request (docs/02 §5): the RS256 access token (iss, aud, sub, upn, tid, mid, sid,
groups, jti, iat, nbf, exp) and the access of its membership, read on every request. The
permissions are Django's: core.access puts the access on the user and user.has_perm answers
(accounts.backends.CompanyPermissionBackend).

  Authenticate  → 401 unauthorized / token_invalid / token_expired
  Require(p)    → 403 membership_inactive, or 403 forbidden "Permissão necessária: p"
  read-only     → 402 subscription_read_only on a write outside /v1/auth, /v1/billing and
                  /v1/support (an unpaid company still asks for help)
"""

from __future__ import annotations

import functools
import hashlib
import logging
import re
import secrets
from dataclasses import dataclass, field
from datetime import UTC, datetime
from pathlib import Path
from uuid import UUID

import jwt
from django.conf import settings

from core import problems
from core.ids import new_id, parse_uuid

log = logging.getLogger("decisao")

INACTIVE = "membership_inactive"


@functools.cache
def _keys():
    private = None
    path = Path(settings.JWT_PRIVATE_KEY_LOCATION)
    if path.exists():
        private = path.read_bytes()
    public = Path(settings.JWT_PUBLIC_KEY_LOCATION).read_bytes()
    return private, public


def issue_token(
    user_id: UUID,
    email: str,
    roles: list[str],
    company: str,
    membership: UUID,
    session: UUID,
    issued: datetime,
    expires: datetime,
) -> str:
    private, _ = _keys()
    if private is None:
        raise RuntimeError("no JWT private key")
    claims = {
        "iss": settings.JWT_ISSUER,
        "aud": settings.JWT_AUDIENCE,
        "sub": str(user_id),
        "upn": email,
        "groups": roles,
        "tid": company,
        "mid": str(membership),
        "sid": str(session),
        "jti": str(new_id()),
        "iat": int(issued.timestamp()),
        "nbf": int(issued.timestamp()),
        "exp": int(expires.timestamp()),
    }
    return jwt.encode(claims, private, algorithm="RS256")


@dataclass
class Claims:
    user_id: UUID
    email: str
    company_id: str
    membership_id: UUID | None
    session_id: UUID | None
    # When the token stops being valid (without the leeway)
    expires_at: datetime | None = None


def validate_token(text: str) -> tuple[Claims | None, str]:
    """The claims of a valid token, or the code of the failure"""
    _, public = _keys()
    try:
        claims = jwt.decode(
            text,
            public,
            algorithms=["RS256"],
            audience=settings.JWT_AUDIENCE,
            issuer=settings.JWT_ISSUER,
            leeway=60,
            options={"require": ["exp"]},
        )
    except jwt.ExpiredSignatureError:
        return None, "token_expired"
    except jwt.PyJWTError:
        return None, "token_invalid"
    user = parse_uuid(claims.get("sub"))
    if user is None:
        return None, "token_invalid"
    text_of = lambda name: claims.get(name) if isinstance(claims.get(name), str) else ""  # noqa: E731
    return (
        Claims(
            user_id=user,
            email=text_of("upn"),
            company_id=text_of("tid"),
            membership_id=parse_uuid(text_of("mid")),
            session_id=parse_uuid(text_of("sid")),
            expires_at=datetime.fromtimestamp(claims["exp"], UTC) if isinstance(claims.get("exp"), int) else None,
        ),
        "",
    )


def opaque_token() -> str:
    """A refresh, invitation or reset token: 32 random bytes in base64url; only its SHA-256 is kept"""
    return secrets.token_urlsafe(32)


def opaque_hash(token: str) -> str:
    return hashlib.sha256(token.encode()).hexdigest()


@dataclass
class Access:
    active: bool = False
    read_only: bool = False
    owner: bool = False
    roles: list[str] = field(default_factory=list)
    permissions: set[str] = field(default_factory=set)
    store_ids: list[UUID] = field(default_factory=list)

    def visible_permissions(self) -> list[str]:
        return ["*"] if self.owner else sorted(self.permissions)


def read_access(company: str, membership_id: UUID) -> Access:
    """The access of the membership: from the shared cache, else as stored now (accounts.access_cache
    drops it when anything it depends on changes)"""
    from django.core.cache import cache

    from accounts import access_cache

    if not access_cache.enabled():
        return load_access(company, membership_id)
    try:
        key = access_cache.key(company, membership_id)
        found = cache.get(key)
    except Exception:  # the cache is down: the database answers, as without it
        log.warning("The access cache is unavailable", exc_info=True)
        return load_access(company, membership_id)
    if found is None:
        found = load_access(company, membership_id)
        try:
            cache.set(key, found, settings.ACCESS_CACHE_SECONDS)
        except Exception:
            log.warning("The access cache is unavailable", exc_info=True)
    return found


def load_access(company: str, membership_id: UUID) -> Access:
    """The access as stored now"""
    from accounts.backends import company_permissions
    from accounts.models import Membership

    membership = (
        Membership.objects.of(company)
        .select_related("tenant", "user")
        .prefetch_related("roles", "stores")
        .filter(id=membership_id)
        .first()
    )
    if membership is None:
        return Access()
    roles = sorted(r.code for r in membership.roles.all())
    from accounts import catalog

    owner = catalog.OWNER in roles
    active = (
        membership.status == "active" and membership.tenant.status == "active" and membership.user.blocked_at is None
    )
    return Access(
        active=active,
        read_only=read_only_of(company),
        owner=owner,
        roles=roles,
        permissions=company_permissions(membership),
        store_ids=sorted(s.id for s in membership.stores.all()),
    )


def read_only_of(company: str) -> bool:
    """The subscription of the company waits for payment: it reads, but writes only to pay"""
    from billing.models import Subscription

    return Subscription.objects.filter(company_id=company, status="read_only").exists()


class Caller:
    """Who makes a request: the claims of the access token and the access of the membership"""

    def __init__(self, claims: Claims, access: Access):
        self.user_id = claims.user_id
        self.email = claims.email
        self.company_id = claims.company_id
        self.membership_id = claims.membership_id
        self.session_id = claims.session_id
        self.expires_at = claims.expires_at
        self.access = access
        self._user = None

    @property
    def user(self):
        """The Django user, with the access of the company for has_perm"""
        if self._user is None:
            from accounts.models import User

            self._user = User.objects.get(id=self.user_id)
            self._user.company_access = self.access
        return self._user

    def company(self) -> str:
        if not self.company_id:
            raise problems.unauthorized()
        return self.company_id

    def require(self, permission: str) -> None:
        if not self.access.active:
            raise problems.forbidden(INACTIVE, "O acesso a esta empresa está suspenso.")
        if not self.can(permission):
            raise problems.forbidden("forbidden", "Permissão necessária: " + permission)

    def allow(self, permission: str) -> str:
        self.require(permission)
        return self.company()

    def can(self, permission: str) -> bool:
        """Django's has_perm on the access of the company (no query: the backend reads it)"""
        from accounts.backends import CompanyPermissionBackend

        holder = _Holder(self.access)
        return CompanyPermissionBackend().has_perm(holder, permission)


class _Holder:
    """A user for the backend without loading the row"""

    def __init__(self, access):
        self.company_access = access
        self.is_active = True


def bearer(request) -> str:
    header = request.headers.get("Authorization", "")
    if len(header) < 7 or header[:7].lower() != "bearer ":
        return ""
    return header[7:].strip()


def _writes(request) -> bool:
    if request.method in ("GET", "HEAD", "OPTIONS"):
        return False
    return not request.path.startswith(("/v1/auth/", "/v1/billing/", "/v1/support/"))


def subscription_read_only() -> problems.Problem:
    return problems.Problem(
        402,
        "subscription_read_only",
        "Assinatura pendente",
        "A empresa está somente leitura até o pagamento da assinatura. "
        "O proprietário regulariza em Configurações > Assinatura.",
    )


def authenticate(request) -> Caller:
    """The caller of a request with a valid token, else 401"""
    cached = getattr(request, "_caller", None)
    if cached is not None:
        return cached
    token = bearer(request)
    if not token:
        raise problems.unauthorized()
    claims, code = validate_token(token)
    if claims is None:
        raise problems.unauthorized(code, "Token de acesso inválido ou expirado.")
    access = Access()
    if claims.company_id and claims.membership_id:
        if not re.fullmatch(r"[0-9A-Z]{12}[0-9]{2}", claims.company_id):
            raise problems.unauthorized("token_invalid", "Token de acesso inválido ou expirado.")
        access = read_access(claims.company_id, claims.membership_id)
        if access.read_only and _writes(request):
            raise subscription_read_only()
    caller = Caller(claims, access)
    request._caller = caller
    return caller


def maybe_authenticate(request) -> Caller | None:
    if not bearer(request):
        return None
    try:
        return authenticate(request)
    except problems.Problem as problem:
        if problem.status == 401:
            return None
        raise


def start(request, permission: str) -> tuple[Caller, str]:
    """The caller (401), the permission (403) and the company"""
    caller = authenticate(request)
    return caller, caller.allow(permission)


def start_with_id(request, permission: str, text: str) -> tuple[Caller, str, UUID]:
    """start for a route of one record: the caller (401), the id (400), then the permission (403)"""
    from core.ids import path_id

    caller = authenticate(request)
    id_ = path_id(text)
    return caller, caller.allow(permission), id_


# ---- the platform (docs/10 §3.1): the same keys for another audience, so a token of a company
# never opens a route of the platform, nor the other way round; between the password and the
# TOTP code, a challenge of 5 minutes for {audience}/platform-mfa carries the account

PLATFORM_ROLES = ("operator", "partner")


def platform_audience(mfa: bool) -> str:
    return settings.JWT_AUDIENCE + ("/platform-mfa" if mfa else "/platform")


def issue_platform(
    account: UUID, email: str, role: str, session: UUID, mfa: bool, issued: datetime, expires: datetime
) -> str:
    private, _ = _keys()
    if private is None:
        raise RuntimeError("no JWT private key")
    claims = {
        "iss": settings.JWT_ISSUER,
        "aud": platform_audience(mfa),
        "sub": str(account),
        "upn": email,
        "role": role,
        "sid": str(session),
        "jti": str(new_id()),
        "iat": int(issued.timestamp()),
        "nbf": int(issued.timestamp()),
        "exp": int(expires.timestamp()),
    }
    return jwt.encode(claims, private, algorithm="RS256")


@dataclass
class PlatformClaims:
    account_id: UUID
    email: str
    role: str
    session_id: UUID


def validate_platform(text: str, mfa: bool) -> tuple[PlatformClaims | None, str]:
    _, public = _keys()
    try:
        claims = jwt.decode(
            text,
            public,
            algorithms=["RS256"],
            audience=platform_audience(mfa),
            issuer=settings.JWT_ISSUER,
            leeway=60,
            options={"require": ["exp"]},
        )
    except jwt.ExpiredSignatureError:
        return None, "token_expired"
    except jwt.PyJWTError:
        return None, "token_invalid"
    account, session = parse_uuid(claims.get("sub")), parse_uuid(claims.get("sid"))
    role = claims.get("role")
    if account is None or session is None or role not in PLATFORM_ROLES:
        return None, "token_invalid"
    email = claims.get("upn") if isinstance(claims.get("upn"), str) else ""
    return PlatformClaims(account, email, role, session), ""


# ---- the second factor of a user (docs/02 §5.6): between the password and the code, a challenge
# of 5 minutes for {audience}/mfa carries the user and the company asked ("" for the one chosen)


def issue_mfa(user: UUID, tenant: str, issued: datetime, expires: datetime) -> str:
    private, _ = _keys()
    if private is None:
        raise RuntimeError("no JWT private key")
    claims = {
        "iss": settings.JWT_ISSUER,
        "aud": settings.JWT_AUDIENCE + "/mfa",
        "sub": str(user),
        "tid": tenant,
        "jti": str(new_id()),
        "iat": int(issued.timestamp()),
        "nbf": int(issued.timestamp()),
        "exp": int(expires.timestamp()),
    }
    return jwt.encode(claims, private, algorithm="RS256")


def validate_mfa(text: str) -> tuple[tuple[UUID, str] | None, str]:
    """The user and the company of a valid challenge, or the code of why it is not"""
    _, public = _keys()
    try:
        claims = jwt.decode(
            text,
            public,
            algorithms=["RS256"],
            audience=settings.JWT_AUDIENCE + "/mfa",
            issuer=settings.JWT_ISSUER,
            leeway=60,
            options={"require": ["exp"]},
        )
    except jwt.ExpiredSignatureError:
        return None, "token_expired"
    except jwt.PyJWTError:
        return None, "token_invalid"
    user = parse_uuid(claims.get("sub"))
    if user is None:
        return None, "token_invalid"
    tenant = claims.get("tid") if isinstance(claims.get("tid"), str) else ""
    return (user, tenant), ""
