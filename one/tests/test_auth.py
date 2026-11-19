"""Signup, signin, tokens, sessions and passwords (docs/02 §5, docs/04 §3), from e2e/auth_test.go"""

from tests.conftest import (
    PASSWORD,
    at,
    cnpj,
    email,
    file_form,
    find,
    json_of,
    numeric_cnpj,
    png_image,
    s,
    session_of,
    signup_body,
    uuid_v7,
)


def test_signup_creates_the_company_with_its_owner(api):
    address, id_ = email("dona"), cnpj()
    body = api.post("/v1/auth/signup", signup_body(address, id_, "Loja A")).expect(201)
    assert isinstance(at(body, "accessToken"), str)
    assert isinstance(at(body, "refreshToken"), str)
    assert at(body, "roles") == ["owner"]
    assert at(body, "permissions") == ["*"]
    assert s(body, "company.id") == id_
    assert s(body, "company.cnpj") == id_
    assert at(body, "company.logoUrl") is None
    assert s(body, "user.email") == address
    assert at(body, "user.avatarUrl") is None
    assert s(body, "companies[0].tenantId") == id_
    api.mailed_token(address, "welcome")


def test_signup_takes_a_numeric_cnpj(api):
    id_ = numeric_cnpj()
    body = api.post("/v1/auth/signup", signup_body(email("dona"), id_, "Loja Numérica")).expect(201)
    assert s(body, "company.id") == id_


def test_signup_refuses_invalid_data_and_existing_company_or_email(api):
    body = api.post(
        "/v1/auth/signup",
        {
            "user": {"name": "X", "email": "bad", "password": "short", "acceptTerms": False},
            "company": {"cnpj": "11111111111111", "legalName": "X", "tradeName": "X"},
        },
    ).problem(422, "validation_error")
    assert isinstance(body["errors"]["user.email"], list), json_of(body)
    owner = api.signup("Loja A")
    api.post("/v1/auth/signup", signup_body(email("outra"), owner.company_id, "Outra")).problem(
        409, "company_already_registered"
    )
    api.post("/v1/auth/signup", signup_body(owner.email, cnpj(), "Outra")).problem(409, "email_already_registered")


def test_signin_checks_the_credentials(api):
    owner = api.signup("Loja A")
    api.post("/v1/auth/signin", {"email": owner.email, "password": "Errada123"}).problem(401, "invalid_credentials")
    api.post("/v1/auth/signin", {"email": email("ninguem"), "password": PASSWORD}).problem(401, "invalid_credentials")
    # The e-mail is compared in lower case
    session = api.signin(owner.email.upper(), PASSWORD)
    me = api.get("/v1/auth/me", session).expect(200)
    assert s(me, "user.email") == owner.email
    assert s(me, "company.tradeName") == "Loja A"
    assert at(me, "roles") == ["owner"]


def test_protected_routes_need_a_valid_token(api):
    api.get("/v1/colors").problem(401, "unauthorized")
    api.send("GET", "/v1/colors", token="not.a.jwt").problem(401, "token_invalid")


def test_refresh_rotates_and_reuse_ends_the_session(api):
    owner = api.signup("Loja A")
    rotated = s(api.post("/v1/auth/refresh", {"refreshToken": owner.refresh}).expect(200), "refreshToken")
    assert rotated != owner.refresh
    # Presenting the old token again revokes the whole family, the newest token too
    api.post("/v1/auth/refresh", {"refreshToken": owner.refresh}).problem(401, "token_invalid")
    api.post("/v1/auth/refresh", {"refreshToken": rotated}).problem(401, "token_invalid")


def test_signout_revokes_the_refresh_token(api):
    owner = api.signup("Loja A")
    api.post("/v1/auth/signout", {"refreshToken": owner.refresh}, owner).expect(204)
    api.post("/v1/auth/refresh", {"refreshToken": owner.refresh}).problem(401, "token_invalid")


def test_sessions_can_be_listed_and_ended(api):
    owner = api.signup("Loja A")
    other = api.signin(owner.email, PASSWORD)
    sessions = api.get("/v1/auth/sessions", owner).expect(200)
    find(sessions, "current", "true")
    family = s(find(sessions, "current", "false"), "familyId")
    api.delete("/v1/auth/sessions/" + family, owner).expect(204)
    api.post("/v1/auth/refresh", {"refreshToken": other.refresh}).expect(401)
    api.delete("/v1/auth/sessions/" + uuid_v7(), owner).problem(404, "not_found")


def test_the_session_keeps_the_ip_of_cloudflare(api):
    """Behind Cloudflare the IP is CF-Connecting-IP, not the first X-Forwarded-For (forgeable); else the first"""
    owner = api.signup("Loja A")

    def signin(headers):
        auth = api.send(
            "POST", "/v1/auth/signin", {"email": owner.email, "password": PASSWORD}, headers=headers
        ).expect(200)
        return session_of(auth, owner.email)

    cloudflare = signin({"CF-Connecting-IP": "203.0.113.7", "X-Forwarded-For": "198.51.100.9, 203.0.113.7"})
    sessions = api.get("/v1/auth/sessions", cloudflare).expect(200)
    assert s(find(sessions, "current", "true"), "ip") == "203.0.113.7"
    proxy = signin({"X-Forwarded-For": "198.51.100.9, 10.0.0.1"})
    sessions = api.get("/v1/auth/sessions", proxy).expect(200)
    assert s(find(sessions, "current", "true"), "ip") == "198.51.100.9"


def test_change_password_ends_the_other_sessions(api):
    owner = api.signup("Loja A")
    other = api.signin(owner.email, PASSWORD)
    api.post(
        "/v1/auth/change-password", {"currentPassword": "Errada123", "newPassword": "Nova@Senha2026"}, owner
    ).invalid("currentPassword")
    api.post("/v1/auth/change-password", {"currentPassword": PASSWORD, "newPassword": "Nova@Senha2026"}, owner).expect(
        204
    )
    api.post("/v1/auth/refresh", {"refreshToken": other.refresh}).expect(401)
    api.post("/v1/auth/refresh", {"refreshToken": owner.refresh}).expect(200)
    api.signin(owner.email, "Nova@Senha2026")


def test_recover_and_reset_the_password(api):
    owner = api.signup("Loja A")
    api.post("/v1/auth/recover-password", {"email": email("ninguem")}).expect(202)
    api.post("/v1/auth/recover-password", {"email": owner.email}).expect(202)
    token = api.mailed_token(owner.email, "reset_password")
    api.post("/v1/auth/reset-password", {"token": token, "newPassword": "123"}).invalid("newPassword")
    api.post("/v1/auth/reset-password", {"token": token, "newPassword": "Outra@Senha2026"}).expect(204)
    # Single use
    api.post("/v1/auth/reset-password", {"token": token, "newPassword": "Outra@Senha2026"}).invalid("token")
    # A reset ends every session
    api.post("/v1/auth/refresh", {"refreshToken": owner.refresh}).expect(401)
    api.signin(owner.email, "Outra@Senha2026")


def test_five_wrong_passwords_lock_the_account(api):
    owner = api.signup("Loja A")
    for _ in range(5):
        api.post("/v1/auth/signin", {"email": owner.email, "password": "Errada123"}).problem(401, "invalid_credentials")
    api.post("/v1/auth/signin", {"email": owner.email, "password": PASSWORD}).problem(401, "account_locked")


def test_me_can_be_updated(api):
    owner = api.signup("Loja A")
    api.put("/v1/auth/me", {"name": "Maria Souza", "phone": "11988887777", "locale": "pt-BR"}, owner).expect(200)
    me = api.get("/v1/auth/me", owner).expect(200)
    assert s(me, "user.name") == "Maria Souza"
    assert s(me, "user.phone") == "11988887777"
    assert at(me, "permissions") == ["*"]
    api.put("/v1/auth/me", {"name": " "}, owner).invalid("name")


def test_the_avatar_and_the_logo_are_images(api):
    owner = api.signup("Loja A")
    body, kind = file_form(png_image(), "a.png", "image/png")
    me = api.send("PUT", "/v1/auth/me/avatar", data=body, content_type=kind, token=owner.access).expect(200)
    assert s(me, "user.avatarUrl").startswith("memory://users/"), json_of(me)
    assert isinstance(at(me, "user.avatarThumbUrl"), str)
    body, kind = file_form(b"texto", "a.txt", "text/plain")
    api.send("PUT", "/v1/auth/me/avatar", data=body, content_type=kind, token=owner.access).problem(
        415, "unsupported_media_type"
    )
    api.delete("/v1/auth/me/avatar", owner).expect(204)
    assert at(api.get("/v1/auth/me", owner).expect(200), "user.avatarUrl") is None
    body, kind = file_form(png_image(), "l.png", "image/png")
    company = api.send("PUT", "/v1/companies/current/logo", data=body, content_type=kind, token=owner.access).expect(
        200
    )
    assert owner.company_id + "/company/logo" in s(company, "logoUrl"), json_of(company)
    seller = api.member(owner, "seller")
    api.send("PUT", "/v1/companies/current/logo", data=body, content_type=kind, token=seller.access).problem(
        403, "forbidden"
    )
    api.delete("/v1/companies/current/logo", owner).expect(204)


def test_an_upload_above_the_limit_names_it(api):
    """Between the upload limit (10 MB) and the body limit (11 MB): the 413 of the image"""
    owner = api.signup("Loja A")
    body, kind = file_form(b"\x89PNG\r\n\x1a\n" + bytes(10 * 1024 * 1024 + 512 * 1024), "g.png", "image/png")
    upload = api.send("PUT", "/v1/auth/me/avatar", data=body, content_type=kind, token=owner.access).problem(
        413, "payload_too_large"
    )
    assert "10 MB" in s(upload, "detail"), json_of(upload)
