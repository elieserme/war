from django.apps import AppConfig


class StockConfig(AppConfig):
    default_auto_field = "django.db.models.BigAutoField"
    name = "stock"

    def ready(self):
        from core.models import versioned
        from stock import models

        versioned(models.StockTransfer, follow=["items"])
        versioned(models.StockTransferItem)
        versioned(models.InventoryCount, follow=["items"])
        versioned(models.InventoryCountItem)
