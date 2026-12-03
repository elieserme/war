"""
The TOTP secrets kept in the clear by allauth's default adapter, sealed (accounts.mfa_adapter):
AES-256-GCM with the key of DJANGO_SECRET_KEY. Back, they are opened again.
"""

from django.db import migrations

PREFIX = "sealed:"


def seal_secrets(apps, schema_editor):
    from core import sealer

    Authenticator = apps.get_model("mfa", "Authenticator")
    for totp in Authenticator.objects.filter(type="totp").iterator():
        secret = totp.data.get("secret")
        if secret and not secret.startswith(PREFIX):
            totp.data = totp.data | {"secret": PREFIX + sealer.seal(secret)}
            totp.save(update_fields=["data"])


def open_secrets(apps, schema_editor):
    from core import sealer

    Authenticator = apps.get_model("mfa", "Authenticator")
    for totp in Authenticator.objects.filter(type="totp").iterator():
        secret = totp.data.get("secret")
        if secret and secret.startswith(PREFIX):
            totp.data = totp.data | {"secret": sealer.unseal(secret[len(PREFIX) :])}
            totp.save(update_fields=["data"])


class Migration(migrations.Migration):
    dependencies = [
        ("accounts", "0009_service_order_questions"),
        ("mfa", "0003_authenticator_type_uniq"),
    ]

    operations = [migrations.RunPython(seal_secrets, open_secrets)]
