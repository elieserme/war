from django.apps import AppConfig


class AccountsConfig(AppConfig):
    name = "accounts"

    def ready(self):
        from accounts import access_cache, models
        from core.models import versioned

        versioned(models.Role)
        versioned(models.Membership)
        versioned(models.Company)
        access_cache.connect()
