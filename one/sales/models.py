"""The sales (docs/04 §8): the order, its items and its payments"""

from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.models import TenantModel

CHANNELS = ("counter", "pos", "mobile", "phone", "online", "field", "desktop")
STATUSES = ("draft", "quote", "confirmed", "completed", "cancelled", "expired")


def money(places: int = 2, **options):
    return MoneyField(max_digits=15, decimal_places=places, default_currency="BRL", **options)


def percent():
    return models.DecimalField(max_digits=7, decimal_places=4, default=0)


class SalesOrder(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=30)
    channel = models.CharField(max_length=10, default="counter")
    status = models.CharField(max_length=20, default="draft")
    customer = models.ForeignKey("registers.Partner", models.PROTECT, null=True, blank=True, related_name="+")
    customer_name = models.CharField(max_length=255, null=True, blank=True)
    customer_document = models.CharField(max_length=14, null=True, blank=True)
    store = models.ForeignKey("registers.Store", models.PROTECT, related_name="+")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    seller = models.ForeignKey("accounts.User", models.PROTECT, null=True, blank=True, related_name="+")
    cash_session = models.ForeignKey(
        "finance.CashSession", models.PROTECT, null=True, blank=True, related_name="sales_orders"
    )
    # The service order it came from (no FK: the service orders come later)
    service_order_id = models.UUIDField(null=True, blank=True)
    issue_date = models.DateField()
    valid_until = models.DateField(null=True, blank=True)
    delivery_date = models.DateField(null=True, blank=True)
    payment_term = models.ForeignKey("registers.PaymentTerm", models.PROTECT, null=True, blank=True, related_name="+")
    subtotal = money(default=0)
    discount_percent = percent()
    general_discount_amount = money(default=0)
    discount_amount = money(default=0)
    freight_amount = money(default=0)
    other_amount = money(default=0)
    total = money(default=0)
    total_cost = money(default=0)
    paid_amount = money(default=0)
    change_amount = money(default=0)
    shipping_address = models.JSONField(null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)
    internal_notes = models.CharField(max_length=5000, null=True, blank=True)
    approved_discount_by = models.UUIDField(null=True, blank=True)
    confirmed_at = models.DateTimeField(null=True, blank=True)
    completed_at = models.DateTimeField(null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    cancel_reason = models.CharField(max_length=1000, null=True, blank=True)
    # Made at a counter without connection (the desktop, docs/12 §4.2)
    offline_at = models.DateTimeField(null=True, blank=True)
    # Made offline, it took more stock than there was: to be checked
    stock_review = models.BooleanField(default=False)
    # Made offline, it joined its cash session after the closing (docs/13 §3.3)
    late_entry = models.BooleanField(default=False)

    class Meta:
        indexes = [
            models.Index(fields=["tenant", "issue_date"], name="ix_sales_order_issue"),
            models.Index(fields=["tenant", "updated_at", "id"], name="ix_sales_order_sync"),
            models.Index(fields=["tenant", "status", "valid_until"], name="ix_sales_order_validity"),
            # The offline sales still to check (the bell, docs/12 §4.2)
            models.Index(
                fields=["tenant", "store"], name="ix_sales_order_stock_review", condition=models.Q(stock_review=True)
            ),
        ]
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_sales_order_number"),
            models.CheckConstraint(condition=Q(channel__in=CHANNELS), name="ck_sales_order_channel"),
            models.CheckConstraint(condition=Q(status__in=STATUSES), name="ck_sales_order_status"),
        ]

    def __str__(self):
        return self.code


class SalesOrderItem(TenantModel):
    sales_order = models.ForeignKey(SalesOrder, models.CASCADE, related_name="items")
    line = models.SmallIntegerField()
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    description = models.CharField(max_length=255)
    unit_code = models.CharField(max_length=10, null=True, blank=True)
    quantity = models.DecimalField(max_digits=15, decimal_places=4)
    unit_price = money()
    discount_percent = percent()
    discount_amount = money(default=0)
    apportioned_discount = money(default=0)
    total = money(default=0)
    unit_cost = money(4, default=0)
    commission_percent = percent()
    notes = models.CharField(max_length=5000, null=True, blank=True)

    def __str__(self):
        return f"{self.line}: {self.description} × {self.quantity}"


class SalesOrderPayment(TenantModel):
    sales_order = models.ForeignKey(SalesOrder, models.CASCADE, related_name="payments")
    payment_method = models.ForeignKey("registers.PaymentMethod", models.PROTECT, related_name="+")
    amount = money()
    installments = models.SmallIntegerField(default=1)
    received_amount = money(null=True, blank=True)
    authorization_code = models.CharField(max_length=60, null=True, blank=True)
    card_brand = models.CharField(max_length=30, null=True, blank=True)
    pix_txid = models.CharField(max_length=100, null=True, blank=True)
    first_due_date = models.DateField(null=True, blank=True)
    notes = models.CharField(max_length=1000, null=True, blank=True)

    def __str__(self):
        return f"{self.payment_method_id}: {self.amount}"


# The kinds of a contract (docs/04 §8.1): of the sale, of the provision of services of the order
CONTRACT_KINDS = ("sale", "service_order")


class ContractTemplate(TenantModel):
    """The text of a contract the company personalized, one per kind (sales/contracts.py)"""

    kind = models.CharField(max_length=20)
    name = models.CharField(max_length=255)
    body = models.CharField(max_length=50000)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(kind__in=CONTRACT_KINDS), name="ck_contract_template_kind"),
            models.UniqueConstraint(fields=["tenant", "kind"], name="uq_contract_template_kind"),
        ]

    def __str__(self):
        return self.name
