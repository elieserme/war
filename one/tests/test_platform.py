"""The platform of the operators (docs/10 §3), ported from the Go API's platform_test.go"""

from urllib.parse import quote

from operators.auth import totp_code
from tests.conftest import PASSWORD, Session, email, operator, operator_account

AUTH = "/v1/platform/auth"


def test_an_operator_signs_in_with_totp(api):
    op, secret = operator(api)
    me = api.get(AUTH + "/me", op).expect(200)
    assert me["email"] == op.email
    assert me["mfaEnabled"] is True
    # Next time: the step is the code, no new secret
    again = api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD}).expect(200)
    assert again["step"] == "totp"
    assert "secret" not in again
    # The code of the step already used is refused; the next step is taken
    api.post(AUTH + "/verify", {"challenge": again["challenge"], "code": totp_code(secret, op.totp_step)}).problem(
        401, "invalid_code"
    )
    api.post(AUTH + "/verify", {"challenge": again["challenge"], "code": totp_code(secret, op.totp_step + 1)}).expect(
        200
    )
    # Wrong password
    api.post(AUTH + "/signin", {"email": op.email, "password": "errada"}).problem(401, "invalid_credentials")
    api.post(AUTH + "/signin", {"email": "ninguem@e2e.test", "password": "errada"}).problem(401, "invalid_credentials")
    # A company token does not open the platform, nor a platform token a company
    owner = api.signup("Loja P")
    api.get("/v1/platform/companies", owner).problem(401, "token_invalid")
    api.get("/v1/auth/me", op).problem(401, "token_invalid")
    # Nor does the challenge
    api.get(AUTH + "/me", Session(again["challenge"], "", "", "", "")).problem(401, "token_invalid")
    # Refresh rotates; used again it ends the session
    refreshed = api.post(AUTH + "/refresh", {"refreshToken": op.refresh}).expect(200)
    api.post(AUTH + "/refresh", {"refreshToken": op.refresh}).problem(401, "token_invalid")
    api.get(AUTH + "/me", Session(refreshed["accessToken"], "", "", "", "")).problem(401, "token_invalid")
    # Five failures in a row lock it (one above)
    challenge = api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD}).expect(200)["challenge"]
    for _ in range(3):
        api.post(AUTH + "/verify", {"challenge": challenge, "code": "000000"}).problem(401, "invalid_code")
    api.post(AUTH + "/verify", {"challenge": challenge, "code": "000001"}).problem(401, "invalid_code")
    api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD}).problem(401, "account_locked")


def test_an_operator_blocks_a_company(api):
    op, _ = operator(api)
    owner = api.signup("Loja Bloqueada")
    seller = api.member(owner, "seller")
    found = api.get("/v1/platform/companies?q=Bloqueada", op).expect(200)
    assert found[0]["id"] == owner.company_id
    assert found[0]["owners"] == owner.email.lower()
    detail = api.get("/v1/platform/companies/" + owner.company_id, op).expect(200)
    assert len(detail["users"]) == 2
    api.post(f"/v1/platform/companies/{owner.company_id}/block", {}, op).invalid("reason")
    blocked = api.post(f"/v1/platform/companies/{owner.company_id}/block", {"reason": "Fraude"}, op).expect(200)
    assert blocked["status"] == "suspended"
    assert blocked["blockedReason"] == "Fraude"
    api.get("/v1/colors", owner).problem(403, "membership_inactive")
    api.post("/v1/auth/refresh", {"refreshToken": seller.refresh}).problem(401, "token_invalid")
    api.post("/v1/auth/signin", {"email": owner.email, "password": PASSWORD}).problem(403, "company_blocked")
    audit = api.get(f"/v1/platform/audit?targetType=company&targetId={owner.company_id}", op).expect(200)
    assert audit[0]["action"] == "company.blocked"
    api.post(f"/v1/platform/companies/{owner.company_id}/unblock", None, op).expect(200)
    again = api.signin(owner.email, PASSWORD)
    api.get("/v1/auth/me", again).expect(200)


def test_an_operator_blocks_a_user_account(api):
    op, _ = operator(api)
    owner = api.signup("Loja U")
    found = api.get("/v1/platform/users?q=" + quote(owner.email), op).expect(200)
    assert found[0]["id"] == owner.user_id
    api.post(f"/v1/platform/users/{owner.user_id}/block", {"reason": "Pedido do titular"}, op).expect(200)
    api.get("/v1/colors", owner).problem(403, "membership_inactive")
    api.post("/v1/auth/signin", {"email": owner.email, "password": PASSWORD}).problem(403, "account_blocked")
    # A wrong password does not tell the account is blocked
    api.post("/v1/auth/signin", {"email": owner.email, "password": "errada123"}).problem(401, "invalid_credentials")
    assert len(api.get("/v1/platform/users?blocked=true&q=" + quote(owner.email), op).expect(200)) == 1
    api.post(f"/v1/platform/users/{owner.user_id}/unblock", None, op).expect(200)
    api.signin(owner.email, PASSWORD)
    # Signing out ends its sessions without blocking
    detail = api.post(f"/v1/platform/users/{owner.user_id}/signout", None, op).expect(200)
    assert detail["sessions"] == 0
    assert detail["blockedAt"] is None
    # The operators are not users of the companies
    assert api.get("/v1/platform/users?q=" + quote(op.email), op).expect(200) == []


def test_operators_manage_operators(api):
    op, _ = operator(api)
    address = email("segundo")
    api.post("/v1/platform/accounts", {"email": address, "name": "Segundo", "password": "curta"}, op).invalid(
        "password"
    )
    second = api.post("/v1/platform/accounts", {"email": address, "name": "Segundo", "password": PASSWORD}, op).expect(
        201
    )
    api.post("/v1/platform/accounts", {"email": address, "name": "Outro", "password": PASSWORD}, op).problem(
        409, "email_already_registered"
    )
    id_ = second["id"]
    api.post(f"/v1/platform/accounts/{op.user_id}/block", None, op).problem(409, "self")
    api.post(f"/v1/platform/accounts/{id_}/block", None, op).expect(200)
    api.post(AUTH + "/signin", {"email": address, "password": PASSWORD}).problem(403, "account_blocked")
    api.post(f"/v1/platform/accounts/{id_}/unblock", None, op).expect(200)
    assert api.put(f"/v1/platform/accounts/{id_}", {"name": "Segunda"}, op).expect(200)["name"] == "Segunda"
    assert len(api.get("/v1/platform/accounts", op).expect(200)) >= 2
    reset = api.post(f"/v1/platform/accounts/{op.user_id}/reset-mfa", None, op).expect(200)
    assert reset["mfaEnabled"] is False
    # Its own session ended with the reset
    api.get(AUTH + "/me", op).problem(401, "token_invalid")
    assert api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD}).expect(200)["step"] == "setup"


def test_an_operator_changes_its_password(api):
    op, _ = operator(api)
    api.put(AUTH + "/password", {"currentPassword": "errada", "newPassword": PASSWORD + "x"}, op).invalid(
        "currentPassword"
    )
    api.put(AUTH + "/password", {"currentPassword": PASSWORD, "newPassword": PASSWORD + "x"}, op).expect(204)
    api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD}).problem(401, "invalid_credentials")
    api.post(AUTH + "/signin", {"email": op.email, "password": PASSWORD + "x"}).expect(200)
    api.post(AUTH + "/signout", {"refreshToken": op.refresh}).expect(204)
    api.get(AUTH + "/me", op).problem(401, "token_invalid")


def test_a_company_user_is_no_operator(api):
    owner = api.signup("Loja Op")
    api.post(AUTH + "/signin", {"email": owner.email, "password": PASSWORD}).problem(401, "invalid_credentials")
    address = email("op")
    operator_account(address)
    api.post("/v1/auth/signin", {"email": address, "password": PASSWORD}).problem(403, "membership_inactive")


def test_the_audit_keeps_the_ip_of_the_operator(api):
    op, _ = operator(api)
    owner = api.signup("Loja IP")
    path = f"/v1/platform/companies/{owner.company_id}"
    api.send(
        "POST",
        path + "/block",
        {"reason": "Teste do IP"},
        op.access,
        {"CF-Connecting-IP": "203.0.113.7", "X-Forwarded-For": "198.51.100.9, 172.69.11.63"},
    ).expect(200)
    audit = api.get(f"/v1/platform/audit?targetType=company&targetId={owner.company_id}", op).expect(200)
    assert audit[0]["action"] == "company.blocked"
    assert audit[0]["ip"] == "203.0.113.7"
    # Without Cloudflare (another proxy), the first X-Forwarded-For
    api.send("POST", path + "/unblock", {}, op.access, {"X-Forwarded-For": "198.51.100.9, 10.0.0.1"}).expect(200)
    audit = api.get(f"/v1/platform/audit?targetType=company&targetId={owner.company_id}", op).expect(200)
    assert audit[0]["ip"] == "198.51.100.9"
