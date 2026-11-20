"""The second factor of the users (docs/02 §5.6), ported from the Go API's mfa_test.go"""

from allauth.mfa.models import Authenticator

from core.audit import now
from operators.auth import step_of, totp_code
from operators.models import PlatformAudit
from tests.conftest import PASSWORD, Session, json_of, mails, operator

MFA = "/v1/auth/mfa"


def app_code(user_id: str, secret: str) -> str:
    """A code of the app now; the step last taken is cleared first, so a test that runs within one
    30 s step can take a code more than once"""
    totp = Authenticator.objects.get(user_id=user_id, type=Authenticator.Type.TOTP)
    totp.data = totp.data | {"last_step": 0}
    totp.save(update_fields=["data"])
    return totp_code(secret, step_of(now()))


def with_mfa(api, session) -> tuple[str, list[str]]:
    """Turns the second factor of the session's user on: its secret and recovery codes"""
    secret = api.post(MFA + "/setup", {}, session).expect(200)["secret"]
    enabled = api.post(MFA + "/enable", {"code": app_code(session.user_id, secret)}, session).expect(200)
    return secret, enabled["recoveryCodes"]


def signin_challenge(api, address: str) -> str:
    reply = api.post("/v1/auth/signin", {"email": address, "password": PASSWORD}).expect(200)
    assert reply["mfaRequired"] is True
    return reply["challenge"]


def test_a_user_turns_on_the_second_factor(api):
    owner = api.signup("Loja MFA")
    other = api.signin(owner.email, PASSWORD)
    assert api.get(MFA, owner).expect(200)["enabled"] is False
    # Enable needs the setup first, and a right code
    api.post(MFA + "/enable", {"code": "123456"}, owner).problem(409, "mfa_setup_required")
    setup = api.post(MFA + "/setup", {}, owner).expect(200)
    secret = setup["secret"]
    assert setup["otpauthUrl"].startswith("otpauth://totp/")
    api.post(MFA + "/enable", {"code": "000000"}, owner).invalid("code")
    codes = api.post(MFA + "/enable", {"code": app_code(owner.user_id, secret)}, owner).expect(200)["recoveryCodes"]
    assert len(codes) == 10
    assert mails(owner.email, "mfa_enabled") == 1
    assert api.get("/v1/auth/me", owner).expect(200)["user"]["mfaEnabled"] is True
    # The other sessions end
    api.post("/v1/auth/refresh", {"refreshToken": other.refresh}).problem(401, "token_invalid")
    api.post(MFA + "/setup", {}, owner).problem(409, "mfa_enabled")

    # The password answers a challenge, which opens nothing but verify
    reply = api.post("/v1/auth/signin", {"email": owner.email, "password": PASSWORD}).expect(200)
    assert reply["mfaRequired"] is True and "accessToken" not in reply
    ch = reply["challenge"]
    api.get("/v1/auth/me", Session(ch, "", "", "", "")).problem(401, "token_invalid")
    api.post(MFA + "/verify", {"challenge": ch, "code": "000000"}).problem(401, "invalid_code")
    auth = api.post(MFA + "/verify", {"challenge": ch, "code": app_code(owner.user_id, secret)}).expect(200)
    assert auth["company"]["id"] == owner.company_id
    # The same step is not taken twice
    code = app_code(owner.user_id, secret)
    api.post(MFA + "/verify", {"challenge": ch, "code": code}).expect(200)
    api.post(MFA + "/verify", {"challenge": ch, "code": code}).problem(401, "invalid_code")

    # A recovery code, in upper case and without the dash too, once
    recovery = codes[0].replace("-", "").upper()
    api.post(MFA + "/verify", {"challenge": ch, "code": recovery}).expect(200)
    api.post(MFA + "/verify", {"challenge": ch, "code": recovery}).problem(401, "invalid_code")
    assert mails(owner.email, "mfa_recovery_used") == 1
    assert api.get(MFA, owner).expect(200)["recoveryCodesLeft"] == 9

    # New recovery codes: the old ones stop working
    fresh = api.post(MFA + "/recovery-codes", {"code": app_code(owner.user_id, secret)}, owner).expect(200)
    api.post(MFA + "/verify", {"challenge": ch, "code": codes[1]}).problem(401, "invalid_code")
    # A recovery code does not make new ones
    api.post(MFA + "/recovery-codes", {"code": fresh["recoveryCodes"][0]}, owner).invalid("code")

    # Off with a recovery code; the password alone signs in again, and the challenge is void
    api.post(MFA + "/disable", {"code": fresh["recoveryCodes"][1]}, owner).expect(204)
    assert mails(owner.email, "mfa_disabled") == 1
    api.post(MFA + "/verify", {"challenge": ch, "code": "123456"}).problem(401, "token_invalid")
    api.post(MFA + "/disable", {"code": "123456"}, owner).problem(409, "mfa_disabled")
    api.signin(owner.email, PASSWORD)


def test_wrong_codes_lock_the_account(api):
    owner = api.signup("Loja Trava")
    with_mfa(api, owner)
    ch = signin_challenge(api, owner.email)
    for _ in range(4):
        api.post(MFA + "/verify", {"challenge": ch, "code": "000000"}).problem(401, "invalid_code")
    # The right password does not clear the count
    ch = signin_challenge(api, owner.email)
    api.post(MFA + "/verify", {"challenge": ch, "code": "000000"}).problem(401, "invalid_code")
    api.post("/v1/auth/signin", {"email": owner.email, "password": PASSWORD}).problem(401, "account_locked")
    api.post(MFA + "/verify", {"challenge": ch, "code": "000000"}).problem(401, "account_locked")


def test_an_invitation_accepted_with_the_password_asks_for_the_code(api):
    first = api.signup("Loja Um")
    secret, _ = with_mfa(api, first)
    second = api.signup("Loja Dois")
    token = api.invite(second, first.email, "seller")
    reply = api.post(f"/v1/auth/invitations/{token}/accept", {"password": PASSWORD}).expect(200)
    assert reply["mfaRequired"] is True
    auth = api.post(MFA + "/verify", {"challenge": reply["challenge"], "code": app_code(first.user_id, secret)}).expect(
        200
    )
    assert auth["company"]["id"] == second.company_id


def test_an_owner_turns_off_the_second_factor_of_a_member(api):
    owner = api.signup("Loja Emergência")
    seller = api.member(owner, "seller")
    with_mfa(api, seller)
    member = api.member_id(owner, seller.email)
    assert api.get(f"/v1/users/{member}", owner).expect(200)["user"]["mfaEnabled"] is True
    # Not by a seller, not on oneself
    mine = api.member_id(owner, owner.email)
    api.post(f"/v1/users/{mine}/reset-mfa", {}, seller).expect(403)
    with_mfa(api, owner)
    api.post(f"/v1/users/{mine}/reset-mfa", {}, owner).problem(409, "self")
    # An admin who is not an owner cannot
    admin = api.member(owner, "admin")
    api.post(f"/v1/users/{member}/reset-mfa", {}, admin).expect(403)

    reset = api.post(f"/v1/users/{member}/reset-mfa", {}, owner).expect(200)
    assert reset["user"]["mfaEnabled"] is False
    assert mails(seller.email, "mfa_disabled") == 1
    assert "mfaResetAt" in json_of(api.get(f"/v1/users/{member}/revisions", owner).expect(200))
    api.post(f"/v1/users/{member}/reset-mfa", {}, owner).problem(409, "mfa_disabled")
    # The password alone signs in now
    api.signin(seller.email, PASSWORD)


def test_an_operator_turns_off_the_second_factor_of_a_user(api):
    op, _ = operator(api)
    owner = api.signup("Loja Suporte MFA")
    with_mfa(api, owner)
    assert api.get(f"/v1/platform/users/{owner.user_id}", op).expect(200)["mfaEnabled"] is True
    api.post(f"/v1/platform/users/{owner.user_id}/reset-mfa", {}, op).invalid("reason")
    detail = api.post(
        f"/v1/platform/users/{owner.user_id}/reset-mfa", {"reason": "Perdeu o celular; identidade conferida"}, op
    ).expect(200)
    assert detail["mfaEnabled"] is False
    assert detail["sessions"] == 0
    assert mails(owner.email, "mfa_disabled") == 1
    assert PlatformAudit.objects.filter(action="user.mfa_reset", target_id=owner.user_id).count() == 1
    # The operator's own second factor is untouched
    assert Authenticator.objects.filter(user_id=op.user_id, type=Authenticator.Type.TOTP).exists()
    api.post(f"/v1/platform/users/{owner.user_id}/reset-mfa", {"reason": "De novo"}, op).problem(409, "mfa_disabled")
    api.post(f"/v1/platform/users/{owner.user_id}/reset-mfa", {"reason": "x"}, owner).problem(401, "token_invalid")
