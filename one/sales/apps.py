from django.apps import AppConfig


class SalesConfig(AppConfig):
    default_auto_field = "django.db.models.BigAutoField"
    name = "sales"

    def ready(self):
        from core.models import versioned
        from sales import models

        versioned(models.SalesOrder, follow=["items", "payments"])
        versioned(models.SalesOrderItem)
        versioned(models.SalesOrderPayment)
        versioned(models.ContractTemplate)
