from django.apps import AppConfig


class FinanceConfig(AppConfig):
    default_auto_field = "django.db.models.BigAutoField"
    name = "finance"

    def ready(self):
        from core.models import versioned
        from finance import models

        versioned(models.CostCenter)
        versioned(models.FinancialAccount)
        versioned(models.FinancialCategory)
        versioned(models.FinancialTitle, follow=["installments"])
        versioned(models.FinancialInstallment)
        versioned(models.FinancialTransfer)
        versioned(models.CashSession)
