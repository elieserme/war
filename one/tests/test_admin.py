"""The Django admin of the operators, with the history of reversion-compare"""

import pytest

from tests.conftest import PASSWORD


@pytest.mark.django_db
def test_an_operator_sees_the_history_of_a_record(api, client):
    from accounts.models import User
    from registers.models import Color

    owner = api.signup("Loja A")
    id_ = api.create(owner, "/v1/colors", {"name": "Azul", "rgb": "#00f"})
    api.put("/v1/colors/" + id_, {"name": "Azul claro", "rgb": "#00f"}, owner).expect(204)
    User.objects.create_superuser("operador@e2e.test", PASSWORD)
    client.force_login(User.objects.get(email="operador@e2e.test"))
    for path in (
        "/django-admin/",
        "/django-admin/registers/color/",
        "/django-admin/accounts/membership/",
        "/django-admin/registers/product/",
        "/django-admin/registers/partner/",
        "/django-admin/finance/financialaccount/",
        "/django-admin/billing/invoice/",
        "/django-admin/billing/plan/",
        "/django-admin/operators/platformaudit/",
    ):
        assert client.get(path, HTTP_ACCEPT="text/html").status_code == 200, path
    color = Color.objects.get(id=id_)
    history = client.get(f"/django-admin/registers/color/{color.pk}/history/", HTTP_ACCEPT="text/html")
    assert history.status_code == 200
    assert "AZUL CLARO" in history.content.decode() or "Azul" in history.content.decode()
    # A user of a company is no operator
    client.logout()
    assert client.get("/django-admin/registers/color/", HTTP_ACCEPT="text/html").status_code == 302


# ---- the login of the admin: password and the code of the authenticator app (operators.admin_site)

LOGIN = "/django-admin/login/"


def admin_login(client, address: str, code: str, password: str = PASSWORD):
    return client.post(
        LOGIN,
        {"username": address, "password": password, "otp": code, "next": "/django-admin/"},
        HTTP_ACCEPT="text/html",
    )


def fresh_code(user_id: str, secret: str) -> str:
    """A code of now, the step last taken cleared (a test may run within one 30 s step)"""
    from allauth.mfa.models import Authenticator

    from core.audit import now
    from operators.auth import step_of, totp_code

    totp = Authenticator.objects.get(user_id=user_id, type=Authenticator.Type.TOTP)
    totp.data = totp.data | {"last_step": 0}
    totp.save(update_fields=["data"])
    return totp_code(secret, step_of(now()))


def signed_in(client) -> bool:
    return client.get("/django-admin/", HTTP_ACCEPT="text/html").status_code == 200


@pytest.mark.django_db
def test_the_admin_asks_for_the_code_of_the_app(api, client):
    from accounts.models import User
    from tests.conftest import operator

    session, secret = operator(api)
    address = session.email

    # The password alone, as the login of Django did, no longer opens the admin
    reply = client.post(LOGIN, {"username": address, "password": PASSWORD}, HTTP_ACCEPT="text/html")
    assert reply.status_code == 200 and not signed_in(client)

    code = fresh_code(session.user_id, secret)
    reply = admin_login(client, address, "000000" if code != "000000" else "111111")
    assert reply.status_code == 200 and "Código inválido" in reply.content.decode()
    assert not signed_in(client)
    assert User.objects.get(email=address).failed_login_count == 1

    code = fresh_code(session.user_id, secret)
    reply = admin_login(client, address, code)
    assert reply.status_code == 302, reply.content.decode()
    assert signed_in(client)
    assert User.objects.get(email=address).failed_login_count == 0

    # A code is taken once
    client.logout()
    reply = admin_login(client, address, code)
    assert reply.status_code == 200 and not signed_in(client)


@pytest.mark.django_db
def test_the_admin_needs_the_second_factor_turned_on(client):
    from tests.conftest import email, operator_account

    address = email("operadora")
    operator_account(address)
    reply = admin_login(client, address, "123456")
    assert reply.status_code == 200 and "Ative o segundo fator" in reply.content.decode()
    assert not signed_in(client)


@pytest.mark.django_db
def test_wrong_codes_lock_the_admin_as_the_platform_signin(api, client):
    from accounts.models import User
    from operators.auth import MAX_FAILED
    from tests.conftest import operator

    session, secret = operator(api)
    code = fresh_code(session.user_id, secret)
    wrong = "000000" if code != "000000" else "111111"
    for _ in range(MAX_FAILED):
        admin_login(client, session.email, wrong)
    assert User.objects.get(email=session.email).locked_until is not None
    # Locked: not even the right password and code get in
    reply = admin_login(client, session.email, code)
    assert reply.status_code == 200 and "bloqueada" in reply.content.decode()
    assert not signed_in(client)
    # And the API's sign-in of the platform is locked too
    api.post("/v1/platform/auth/signin", {"email": session.email, "password": PASSWORD}).expect(401)


@pytest.mark.django_db
def test_a_blocked_account_loses_the_admin(api, client):
    from accounts.models import User
    from core.audit import now
    from tests.conftest import operator

    session, secret = operator(api)
    assert admin_login(client, session.email, fresh_code(session.user_id, secret)).status_code == 302
    assert signed_in(client)
    User.objects.filter(email=session.email).update(blocked_at=now())
    assert not signed_in(client)
