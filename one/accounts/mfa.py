"""
The second factor of a user (docs/02 §5.6), optional, as the Go API's: the TOTP of an authenticator
app and 10 recovery codes, each taken once. With it on, the password answers a challenge
(mfaRequired) and POST /v1/auth/mfa/verify with the challenge and a code answers the tokens. The
user turns it on (setup, then enable with a code of the app) and off (with a code); an owner of a
company of the user, or the support, turns it off when the phone and the codes are lost.

The TOTP is allauth.mfa's Authenticator, as the platform accounts' (operators.auth): its secret
sealed by the MFA adapter (accounts.mfa_adapter, AES-256-GCM), its data with the last step taken
and when it was turned on. The recovery codes are an Authenticator of RECOVERY_CODES whose data
keeps their hashes (the codes of the Go API: xxxxx-xxxxx, SHA-256). Wrong codes count as wrong
passwords: five in a row lock the account for 15 minutes.
"""

from __future__ import annotations

import hashlib
import json
import secrets
from datetime import timedelta
from pathlib import Path

from allauth.mfa.models import Authenticator
from allauth.mfa.totp.internal.auth import generate_totp_secret
from allauth.mfa.utils import decrypt, encrypt
from django.conf import settings
from django.db import transaction

from accounts import memberships
from accounts.models import Company, RefreshToken, User
from accounts.users import answer, memberships_of
from accounts.views import check_not_blocked, choose_company, client_of, issue, revoke_user
from core import access, audit, mail, problems
from core.audit import Tx, now
from core.http import body_of, no_content, ok, required, text_of
from core.ids import path_id
from core.json import instant
from core.openapi import SCHEMAS
from core.resources import View
from core.spec import NOT_BLANK, Errors, check
from operators.auth import check_totp, fail, mfa_enabled, totp_of, totp_url

# The schemas of these routes, as the Go API's docs (api/internal/docs/custom.json)
SCHEMAS.update(json.loads((Path(__file__).parent / "mfa_schemas.json").read_text(encoding="utf-8")))

CHALLENGE_TTL = timedelta(minutes=5)
RECOVERY_COUNT = 10
RECOVERY_CHARS = "abcdefghjkmnpqrstuvwxyz23456789"
RECOVERY_LEN = 10
LOCKED = "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."
INVALID_CODE = "Código inválido ou já usado."


def security_link() -> str:
    return settings.WEB_URL + "/account/security"


# ---- the recovery codes


def _normalized(code: str) -> str:
    return code.strip().replace("-", "").replace(" ", "").lower()


def recovery_hash(code: str) -> str:
    """SHA-256 of the code without dashes nor spaces, in lower case (50 bits of chance: no slow hash)"""
    return hashlib.sha256(("decisao/recovery/" + _normalized(code)).encode()).hexdigest()


def is_recovery_code(code: str) -> bool:
    """Whether the text has the shape of a recovery code (not of a TOTP code)"""
    return len(_normalized(code)) == RECOVERY_LEN


def new_recovery_codes() -> tuple[list[str], list[str]]:
    """The codes to show once (xxxxx-xxxxx, without the letters and digits that look alike) and
    their hashes to keep"""
    codes = []
    for _ in range(RECOVERY_COUNT):
        raw = "".join(secrets.choice(RECOVERY_CHARS) for _ in range(RECOVERY_LEN))
        codes.append(raw[: RECOVERY_LEN // 2] + "-" + raw[RECOVERY_LEN // 2 :])
    return codes, [recovery_hash(c) for c in codes]


def recovery_of(user_id, lock: bool = False) -> Authenticator | None:
    query = Authenticator.objects.filter(user_id=user_id, type=Authenticator.Type.RECOVERY_CODES)
    if lock:
        query = query.select_for_update()
    return query.first()


def keep_recovery(user: User, hashes: list[str]) -> None:
    Authenticator.objects.update_or_create(
        user=user, type=Authenticator.Type.RECOVERY_CODES, defaults={"data": {"hashes": hashes}}
    )


def recovery_left(user_id) -> int:
    row = recovery_of(user_id)
    return len(row.data.get("hashes", [])) if row else 0


def turn_off(user_id) -> None:
    Authenticator.objects.filter(
        user_id=user_id, type__in=[Authenticator.Type.TOTP, Authenticator.Type.RECOVERY_CODES]
    ).delete()


def reset(user_id, moment) -> bool:
    """Turns the second factor of the user off (an owner or the support) and ends every session of
    the user; whether it was on"""
    if not mfa_enabled(totp_of(user_id, lock=True)):
        return False
    turn_off(user_id)
    User.objects.filter(id=user_id).update(updated_at=moment)
    RefreshToken.objects.filter(user_id=user_id, revoked_at__isnull=True).update(revoked_at=moment)
    return True


# ---- the codes


def check_code(user: User, totp: Authenticator | None, code: str, moment) -> tuple[bool, bool]:
    """Takes the code (of the app, or a recovery code) and records its use: whether it was right and
    whether it was a recovery code"""
    if is_recovery_code(code):
        row = recovery_of(user.id, lock=True)
        hashes = list(row.data.get("hashes", [])) if row else []
        wanted = recovery_hash(code)
        if wanted not in hashes:
            return False, True
        hashes.remove(wanted)
        row.data = row.data | {"hashes": hashes}
        row.last_used_at = moment
        row.save(update_fields=["data", "last_used_at"])
        return True, True
    if totp is None:
        return False, False
    step = check_totp(decrypt(totp.data["secret"]), code.replace(" ", ""), moment, totp.data.get("last_step", 0))
    if step is None:
        return False, False
    totp.data = totp.data | {"last_step": step}
    totp.last_used_at = moment
    totp.save(update_fields=["data", "last_used_at"])
    return True, False


def challenge(user_id, tenant: str | None) -> dict:
    """The answer of a password right for a user with the second factor"""
    moment = now()
    expires = moment + CHALLENGE_TTL
    token = access.issue_mfa(user_id, tenant or "", moment, expires)
    return {"mfaRequired": True, "challenge": token, "challengeExpiresAt": instant(expires)}


def code_of(request, *names) -> list[str]:
    body = required(body_of(request))
    values = [text_of(body, n) for n in names]
    e = Errors()
    for name, value in zip(names, values, strict=True):
        check(e, name, value, [NOT_BLANK])
    e.check()
    return values


def check_unlocked(user: User, moment) -> None:
    if user.locked_until is not None and user.locked_until > moment:
        raise problems.unauthorized("account_locked", LOCKED)


# ---- the routes of the user


class Verify(View):
    """
    POST /v1/auth/mfa/verify: the challenge of the signin and a code of the app or a recovery code
    give the tokens of the session. A wrong code → 401 invalid_code (and counts towards the lock);
    a challenge expired → 401 token_expired.
    """

    openapi_request, openapi_response = "MfaVerifyInput", "AuthResponse"

    def post(self, request):
        challenge_text, code = code_of(request, "challenge", "code")
        claims, reason = access.validate_mfa(challenge_text)
        if claims is None:
            raise problems.unauthorized(reason, "O desafio expirou. Entre de novo com a senha.")
        user_id, tenant = claims
        failure = None
        with transaction.atomic():
            moment = now()
            user = User.objects.select_for_update().filter(id=user_id).first()
            if user is None:
                raise problems.unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.")
            check_unlocked(user, moment)
            totp = totp_of(user.id, lock=True)
            if not mfa_enabled(totp):
                # Turned off since the password: the challenge is no longer of a second factor
                raise problems.unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.")
            right, recovery = check_code(user, totp, code, moment)
            if not right:
                fail(user, moment)
                failure = problems.unauthorized("invalid_code", INVALID_CODE)
            else:
                User.objects.filter(id=user.id).update(last_login=moment, failed_login_count=0, locked_until=None)
                check_not_blocked(user)
                company = choose_company(user, tenant or None)
                response, _ = issue(user, company, None, client_of(request))
                if recovery:
                    mail.enqueue(
                        user.email,
                        "mfa_recovery_used",
                        {"name": user.name, "left": str(recovery_left(user.id)), "link": security_link()},
                    )
        if failure is not None:
            raise failure
        return ok(response)


class Status(View):
    """GET /v1/auth/mfa: whether the second factor is on, since when and the recovery codes left"""

    openapi_response = "MfaStatus"

    def get(self, request):
        caller = access.authenticate(request)
        totp = totp_of(caller.user_id)
        on = mfa_enabled(totp)
        return ok(
            {
                "enabled": on,
                "enabledAt": totp.data["enabled_at"] if on else None,
                "recoveryCodesLeft": recovery_left(caller.user_id) if on else 0,
            }
        )


class Setup(View):
    """POST /v1/auth/mfa/setup: a new secret and its otpauth:// URL for the QR code, kept until
    enable confirms it; 409 mfa_enabled when it is on already"""

    openapi_response = "MfaSetup"

    def post(self, request):
        caller = access.authenticate(request)
        with transaction.atomic():
            totp = totp_of(caller.user_id, lock=True)
            if mfa_enabled(totp):
                raise problems.conflict("mfa_enabled", "O segundo fator já está ativo.")
            secret = generate_totp_secret()
            data = {"secret": encrypt(secret), "last_step": 0, "enabled_at": None}
            if totp is None:
                Authenticator.objects.create(user_id=caller.user_id, type=Authenticator.Type.TOTP, data=data)
            else:
                totp.data = data
                totp.save(update_fields=["data"])
        return ok({"secret": secret, "otpauthUrl": totp_url(caller.email, secret)})


def change(request, app: bool, pre, apply):
    """Checks the state (pre: a 409), then the code (the code of the app only, with app; or a
    recovery code too), then runs apply on the user of the token, locked"""
    caller = access.authenticate(request)
    (code,) = code_of(request, "code")
    failure = None
    with transaction.atomic():
        moment = now()
        user = User.objects.select_for_update().get(id=caller.user_id)
        check_unlocked(user, moment)
        totp = totp_of(user.id, lock=True)
        pre(totp)
        if app and is_recovery_code(code):
            raise problems.invalid("code", INVALID_CODE)
        right, _ = check_code(user, totp, code, moment)
        if not right:
            fail(user, moment)
            failure = problems.invalid("code", INVALID_CODE)
        else:
            result = apply(user, totp, caller, moment)
    if failure is not None:
        raise failure
    return no_content() if result is None else ok(result)


def must_be_on(totp) -> None:
    if not mfa_enabled(totp):
        raise problems.conflict("mfa_disabled", "O segundo fator não está ativo.")


class Enable(View):
    """POST /v1/auth/mfa/enable: a code of the app from the secret of the setup turns the second
    factor on; answers the recovery codes (shown once) and ends the other sessions"""

    openapi_request, openapi_response = "MfaCodeInput", "MfaRecoveryCodes"

    def post(self, request):
        def pre(totp):
            if mfa_enabled(totp):
                raise problems.conflict("mfa_enabled", "O segundo fator já está ativo.")
            if totp is None:
                raise problems.conflict("mfa_setup_required", "Comece pela leitura do QR code (setup).")

        def apply(user, totp, caller, moment):
            codes, hashes = new_recovery_codes()
            totp.data = totp.data | {"enabled_at": instant(moment)}
            totp.save(update_fields=["data"])
            keep_recovery(user, hashes)
            User.objects.filter(id=user.id).update(updated_at=moment)
            revoke_user(user.id, caller.session_id)
            mail.enqueue(user.email, "mfa_enabled", {"name": user.name, "link": security_link()})
            return {"recoveryCodes": codes}

        return change(request, True, pre, apply)


class Disable(View):
    """POST /v1/auth/mfa/disable: a code of the app or a recovery code turns it off"""

    openapi_request = "MfaCodeInput"

    def post(self, request):
        def apply(user, totp, caller, moment):
            turn_off(user.id)
            User.objects.filter(id=user.id).update(updated_at=moment)
            mail.enqueue(user.email, "mfa_disabled", {"name": user.name, "by": "você mesmo", "link": security_link()})

        return change(request, False, must_be_on, apply)


class NewRecoveryCodes(View):
    """POST /v1/auth/mfa/recovery-codes: a code of the app gives 10 new recovery codes, and the old
    ones stop working"""

    openapi_request, openapi_response = "MfaCodeInput", "MfaRecoveryCodes"

    def post(self, request):
        def apply(user, totp, caller, moment):
            codes, hashes = new_recovery_codes()
            keep_recovery(user, hashes)
            return {"recoveryCodes": codes}

        return change(request, True, must_be_on, apply)


# ---- the emergency


class ResetMember(View):
    """
    POST /v1/users/{id}/reset-mfa: an owner turns off the second factor of a member who lost the
    phone and the recovery codes. The member's sessions end, they hear of it by e-mail, and it goes
    to the history of the membership. Only an owner, of an active member; not on oneself (that is
    /auth/mfa/disable, with a code); 409 mfa_disabled when it is not on.
    """

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "users.update", id)
        if not caller.access.owner:
            raise problems.forbidden("forbidden", "Só um proprietário pode desativar o segundo fator de outro usuário.")
        with Tx(tenant, caller.user_id) as tx:
            m = memberships_of(tenant).select_for_update(of=("self",)).filter(id=id_).first()
            if m is None:
                raise problems.not_found()
            if m.status != "active":
                raise problems.conflict("membership_inactive", "Só para um usuário ativo na empresa.")
            if m.user_id == caller.user_id:
                raise problems.conflict("self", "Para desativar o seu segundo fator, use Minha conta > Segurança.")
            if not reset(m.user_id, tx.now):
                raise problems.conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.")
            tx.audit(
                memberships.ENTITY,
                m.id,
                audit.RevType.UPDATE,
                memberships.snapshot(m) | {"mfaResetAt": instant(tx.now)},
                [m],
            )
            owner = User.objects.get(id=caller.user_id).name
            company = Company.objects.get(id=tenant).trade_name
            mail.enqueue(
                m.user.email,
                "mfa_disabled",
                {"name": m.user.name, "by": f"{owner}, proprietário de {company}", "link": security_link()},
            )
        return ok(answer(tenant, id_))


def platform_reset(request, id: str):
    """POST /v1/platform/users/{id}/reset-mfa with the reason: the support turns off the second
    factor of a user who lost the phone and the recovery codes, after checking who asks"""
    from operators.auth import audit as platform_audit
    from operators.auth import operator
    from operators.views import reason_of, user_detail, users

    caller = operator(request)
    id_ = path_id(id)
    reason = reason_of(request)
    with transaction.atomic():
        moment = now()
        user = users().filter(id=id_).first()
        if user is None:
            raise problems.not_found()
        if not reset(id_, moment):
            raise problems.conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.")
        mail.enqueue(
            user.email,
            "mfa_disabled",
            {"name": user.name, "by": "o suporte da plataforma", "link": security_link()},
        )
        platform_audit(caller, "user.mfa_reset", "user", str(id_), {"reason": reason})
    return ok(user_detail(id_))


class PlatformReset(View):
    def post(self, request, id):
        return platform_reset(request, id)
