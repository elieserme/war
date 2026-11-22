from django.apps import AppConfig


class FiscalConfig(AppConfig):
    """The emission of NF-e and NFS-e by the ACBr API (docs/11)"""

    default_auto_field = "django.db.models.BigAutoField"
    name = "fiscal"
