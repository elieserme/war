from django.apps import AppConfig


class SupportConfig(AppConfig):
    """The support tickets (docs/04 §15): the company asks, the platform answers"""

    default_auto_field = "django.db.models.BigAutoField"
    name = "support"
