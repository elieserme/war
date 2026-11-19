"""The starting plans (prices and limits are edited by the operators); Essencial is the signup's"""

import uuid
from decimal import Decimal

from django.db import migrations
from django.utils import timezone

PLANS = [
    ("01a1f000-0000-7000-8000-000000000001", "essencial", "Essencial", "Para começar: uma loja e poucos usuários",
     "79.90", 3, 1, True, 1),
    ("01a1f000-0000-7000-8000-000000000002", "profissional", "Profissional", "Para a loja que cresce, com filiais",
     "149.90", 10, 3, False, 2),
    ("01a1f000-0000-7000-8000-000000000003", "empresarial", "Empresarial", "Sem limite de usuários nem de lojas",
     "299.90", None, None, False, 3),
]


def plans(apps, schema_editor):
    Plan = apps.get_model("billing", "Plan")
    moment = timezone.now()
    for id_, code, name, description, price, users, stores, default, order in PLANS:
        Plan.objects.create(
            id=uuid.UUID(id_), code=code, name=name, description=description, price=Decimal(price),
            price_currency="BRL", max_users=users, max_stores=stores, is_default=default, sort_order=order,
            created_at=moment,
        )


def remove(apps, schema_editor):
    apps.get_model("billing", "Plan").objects.filter(id__in=[uuid.UUID(p[0]) for p in PLANS]).delete()


class Migration(migrations.Migration):
    dependencies = [("billing", "0001_initial")]

    operations = [migrations.RunPython(plans, remove)]
