"""The TOTP secrets are sealed in the database (accounts.mfa_adapter), never kept in the clear"""

import importlib

import pytest
from allauth.mfa.models import Authenticator

from accounts.mfa_adapter import PREFIX, unseal
from tests.conftest import operator


@pytest.mark.django_db
def test_the_totp_secret_is_sealed_in_the_database(api):
    session, secret = operator(api)
    stored = Authenticator.objects.get(user_id=session.user_id, type=Authenticator.Type.TOTP).data["secret"]
    assert stored.startswith(PREFIX)
    assert secret not in stored
    assert unseal(stored) == secret


def test_a_secret_not_sealed_is_refused():
    with pytest.raises(ValueError):
        unseal("JBSWY3DPEHPK3PXP")
    with pytest.raises(ValueError):
        unseal(PREFIX + "bm90IHNlYWxlZA==")


@pytest.mark.django_db
def test_the_migration_seals_the_secrets_kept_in_the_clear(api):
    from django.apps import apps

    migration = importlib.import_module("accounts.migrations.0010_seal_mfa_secrets")
    session, secret = operator(api)
    totp = Authenticator.objects.get(user_id=session.user_id, type=Authenticator.Type.TOTP)
    # As allauth's default adapter kept it
    totp.data = totp.data | {"secret": secret}
    totp.save(update_fields=["data"])

    migration.seal_secrets(apps, None)
    totp.refresh_from_db()
    sealed = totp.data["secret"]
    assert sealed.startswith(PREFIX) and unseal(sealed) == secret
    # Once: a sealed secret is not sealed again
    migration.seal_secrets(apps, None)
    totp.refresh_from_db()
    assert totp.data["secret"] == sealed

    migration.open_secrets(apps, None)
    totp.refresh_from_db()
    assert totp.data["secret"] == secret
