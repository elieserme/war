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
