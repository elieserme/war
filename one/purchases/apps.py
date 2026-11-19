from django.apps import AppConfig


class PurchasesConfig(AppConfig):
    default_auto_field = "django.db.models.BigAutoField"
    name = "purchases"

    def ready(self):
        from core.models import versioned
        from purchases import models

        versioned(models.PurchaseOrder, follow=["items"])
        versioned(models.PurchaseOrderItem)
        versioned(models.PurchaseReceipt, follow=["items"])
        versioned(models.PurchaseReceiptItem)
