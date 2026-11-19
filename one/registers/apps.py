from django.apps import AppConfig


class RegistersConfig(AppConfig):
    name = "registers"

    def ready(self):
        from core.models import versioned
        from registers import models

        versioned(models.Store)
        versioned(models.Unit)
        versioned(models.Brand, follow=["models"])
        versioned(models.BrandModel)
        versioned(models.Color)
        versioned(models.Warehouse)
        versioned(models.ProductCategory)
        versioned(models.Product)
        versioned(models.ProductImage)
        versioned(models.PaymentTerm)
        versioned(models.PaymentMethod)
        versioned(models.Partner, follow=["addresses", "contacts"])
        versioned(models.PartnerAddress)
        versioned(models.PartnerContact)
