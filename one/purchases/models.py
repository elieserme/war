"""The purchases (docs/04 §7): orders to suppliers and receipts of goods"""

from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.models import TenantModel

ORDER_STATUSES = ("draft", "sent", "partially_received", "received", "cancelled")
RECEIPT_STATUSES = ("draft", "confirmed", "cancelled")


def money(places: int = 2, **options):
    return MoneyField(max_digits=15, decimal_places=places, default_currency="BRL", **options)


def quantity_field(**options):
    return models.DecimalField(max_digits=15, decimal_places=4, **options)


class PurchaseOrder(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=30)
    supplier = models.ForeignKey("registers.Partner", models.PROTECT, related_name="+")
    store = models.ForeignKey("registers.Store", models.PROTECT, related_name="+")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    status = models.CharField(max_length=20, default="draft")
    issue_date = models.DateField()
    expected_date = models.DateField(null=True, blank=True)
    payment_term = models.ForeignKey("registers.PaymentTerm", models.PROTECT, null=True, blank=True, related_name="+")
    subtotal = money(default=0)
    discount_amount = money(default=0)
    freight_amount = money(default=0)
    other_costs = money(default=0)
    total = money(default=0)
    notes = models.CharField(max_length=5000, null=True, blank=True)
    internal_notes = models.CharField(max_length=5000, null=True, blank=True)
    sent_at = models.DateTimeField(null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    cancel_reason = models.CharField(max_length=1000, null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_purchase_order_number"),
            models.CheckConstraint(condition=Q(status__in=ORDER_STATUSES), name="ck_purchase_order_status"),
        ]

    def __str__(self):
        return self.code


class PurchaseOrderItem(TenantModel):
    purchase_order = models.ForeignKey(PurchaseOrder, models.CASCADE, related_name="items")
    line = models.SmallIntegerField()
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    description = models.CharField(max_length=255)
    supplier_sku = models.CharField(max_length=60, null=True, blank=True)
    quantity = quantity_field()
    received_quantity = quantity_field(default=0)
    unit_cost = money(4)
    discount_amount = money(default=0)
    total = money(default=0)

    def __str__(self):
        return f"{self.line}: {self.description} × {self.quantity}"


class PurchaseReceipt(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=30)
    purchase_order = models.ForeignKey(PurchaseOrder, models.PROTECT, null=True, blank=True, related_name="receipts")
    supplier = models.ForeignKey("registers.Partner", models.PROTECT, related_name="+")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    status = models.CharField(max_length=20, default="draft")
    invoice_number = models.CharField(max_length=20, null=True, blank=True)
    invoice_series = models.CharField(max_length=5, null=True, blank=True)
    invoice_key = models.CharField(max_length=44, null=True, blank=True)
    invoice_date = models.DateField(null=True, blank=True)
    received_at = models.DateTimeField(null=True, blank=True)
    subtotal = money(default=0)
    discount_amount = money(default=0)
    freight_amount = money(default=0)
    other_costs = money(default=0)
    total = money(default=0)
    generate_payable = models.BooleanField(default=True)
    payment_term = models.ForeignKey("registers.PaymentTerm", models.PROTECT, null=True, blank=True, related_name="+")
    financial_category = models.ForeignKey(
        "finance.FinancialCategory", models.PROTECT, null=True, blank=True, related_name="+"
    )
    notes = models.CharField(max_length=5000, null=True, blank=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_purchase_receipt_number"),
            # An invoice is received once, unless its receipt was cancelled
            models.UniqueConstraint(
                fields=["tenant", "invoice_key"],
                condition=Q(invoice_key__isnull=False) & ~Q(status="cancelled"),
                name="uq_purchase_receipt_invoice_key",
            ),
            models.CheckConstraint(condition=Q(status__in=RECEIPT_STATUSES), name="ck_purchase_receipt_status"),
        ]

    def __str__(self):
        return self.code


class PurchaseReceiptItem(TenantModel):
    receipt = models.ForeignKey(PurchaseReceipt, models.CASCADE, related_name="items")
    purchase_order_item = models.ForeignKey(PurchaseOrderItem, models.SET_NULL, null=True, blank=True, related_name="+")
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    description = models.CharField(max_length=255)
    quantity = quantity_field()
    unit_cost = money(4)
    discount_amount = money(default=0)
    apportioned_costs = money(default=0)
    total = money(default=0)
    update_sale_price = models.BooleanField(default=False)
    new_sale_price = money(null=True, blank=True)

    def __str__(self):
        return f"{self.description} × {self.quantity}"
