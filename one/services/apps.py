from django.apps import AppConfig


class ServicesConfig(AppConfig):
    default_auto_field = "django.db.models.BigAutoField"
    name = "services"

    def ready(self):
        from core.models import versioned
        from services import models

        versioned(models.ServiceOrder, follow=["equipments", "items", "answers"])
        versioned(models.ServiceOrderEquipment)
        versioned(models.ServiceOrderItem)
        versioned(models.ServiceOrderAnswer)
        versioned(models.ServiceOrderQuestion)
