"""
The stock (docs/04 §6): the balance of each product in each warehouse, the movements (the
kardex), the transfers between warehouses and the inventory counts.
"""

from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.ids import new_id
from core.models import TenantModel, TenantQuerySet

REASONS = (
    "initial",
    "purchase",
    "sale",
    "sale_return",
    "service_order",
    "service_order_return",
    "adjustment",
    "transfer_in",
    "transfer_out",
    "inventory",
    "loss",
    "internal_use",
    "reversal",
)


def cost(places: int = 4, **options):
    return MoneyField(max_digits=15, decimal_places=places, default_currency="BRL", **options)


class StockBalance(models.Model):
    """The stock of a product in a warehouse: quantity is what is physically there, reserved what
    confirmed sales hold, average_cost the weighted average cost of the units there"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    tenant = models.ForeignKey("accounts.Company", models.CASCADE, related_name="+", db_index=False)
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="balances")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="balances")
    quantity = models.DecimalField(max_digits=15, decimal_places=4, default=0)
    reserved_quantity = models.DecimalField(max_digits=15, decimal_places=4, default=0)
    average_cost = cost(default=0)
    last_movement_at = models.DateTimeField(null=True, blank=True)
    updated_at = models.DateTimeField()

    objects = TenantQuerySet.as_manager()

    class Meta:
        constraints = [
            models.UniqueConstraint(
                fields=["tenant", "product", "warehouse"], name="uq_stock_balance_product_warehouse"
            )
        ]
        indexes = [models.Index(fields=["tenant", "updated_at", "id"], name="ix_stock_balance_sync")]

    def __str__(self):
        return f"{self.product_id} @ {self.warehouse_id}: {self.quantity}"


class StockMovement(models.Model):
    """A line of the kardex: never changed, a reversal is another movement"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    tenant = models.ForeignKey("accounts.Company", models.CASCADE, related_name="+", db_index=False)
    created_at = models.DateTimeField()
    created_by = models.UUIDField(null=True, blank=True)
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="movements")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="movements")
    direction = models.CharField(max_length=3)
    reason = models.CharField(max_length=30)
    quantity = models.DecimalField(max_digits=15, decimal_places=4)
    unit_cost = cost()
    total_cost = cost(2)
    balance_after = models.DecimalField(max_digits=15, decimal_places=4)
    average_cost_after = cost()
    source_type = models.CharField(max_length=30, null=True, blank=True)
    source_id = models.UUIDField(null=True, blank=True)
    reversal_of = models.ForeignKey("self", models.PROTECT, null=True, blank=True, related_name="reversals")
    notes = models.TextField(null=True, blank=True)
    occurred_at = models.DateTimeField()

    objects = TenantQuerySet.as_manager()

    class Meta:
        indexes = [
            models.Index(fields=["tenant", "product", "occurred_at"], name="ix_stock_movement_product"),
            models.Index(fields=["tenant", "source_type", "source_id"], name="ix_stock_movement_source"),
        ]
        constraints = [
            models.CheckConstraint(condition=Q(direction__in=("in", "out")), name="ck_stock_movement_direction"),
            models.CheckConstraint(condition=Q(reason__in=REASONS), name="ck_stock_movement_reason"),
        ]

    def __str__(self):
        return f"{self.direction} {self.quantity} {self.reason}"


class StockTransfer(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=20)
    from_warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    to_warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    status = models.CharField(max_length=20, default="draft")
    completed_at = models.DateTimeField(null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_stock_transfer_number"),
            models.CheckConstraint(
                condition=Q(status__in=("draft", "completed", "cancelled")), name="ck_stock_transfer_status"
            ),
        ]

    def __str__(self):
        return self.code


class StockTransferItem(TenantModel):
    transfer = models.ForeignKey(StockTransfer, models.CASCADE, related_name="items")
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    quantity = models.DecimalField(max_digits=15, decimal_places=4)

    def __str__(self):
        return f"{self.product_id} × {self.quantity}"


class InventoryCount(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=20)
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    scope = models.CharField(max_length=20, default="full")
    category = models.ForeignKey("registers.ProductCategory", models.PROTECT, null=True, blank=True, related_name="+")
    status = models.CharField(max_length=20, default="open")
    started_at = models.DateTimeField(null=True, blank=True)
    closed_at = models.DateTimeField(null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_inventory_count_number"),
            models.CheckConstraint(condition=Q(scope__in=("full", "category", "selected")), name="ck_inventory_scope"),
            models.CheckConstraint(
                condition=Q(status__in=("open", "counting", "closed", "cancelled")), name="ck_inventory_status"
            ),
        ]

    def __str__(self):
        return self.code


class InventoryCountItem(TenantModel):
    inventory_count = models.ForeignKey(InventoryCount, models.CASCADE, related_name="items")
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    expected_quantity = models.DecimalField(max_digits=15, decimal_places=4, null=True, blank=True)
    counted_quantity = models.DecimalField(max_digits=15, decimal_places=4, null=True, blank=True)
    counted_by = models.UUIDField(null=True, blank=True)
    counted_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "inventory_count", "product"], name="uq_inventory_count_item")
        ]

    def __str__(self):
        return f"{self.product_id}: {self.counted_quantity}"
