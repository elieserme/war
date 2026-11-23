"""
The plans, the subscriptions, the invoices and their payments (docs/10 §2-3): global tables, the
platform manages them across the companies.
"""

from django.conf import settings
from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.ids import new_id


def money(**options):
    return MoneyField(max_digits=12, decimal_places=2, default_currency="BRL", **options)


class Plan(models.Model):
    """Never deleted (a subscription points to it), only deactivated; the default is the signup's"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    code = models.CharField(max_length=50, unique=True)
    name = models.CharField(max_length=100)
    description = models.CharField(max_length=500, null=True, blank=True)
    price = money()
    max_users = models.IntegerField(null=True, blank=True)
    max_stores = models.IntegerField(null=True, blank=True)
    active = models.BooleanField(default=True)
    public = models.BooleanField(default=True)
    is_default = models.BooleanField(default=False)
    sort_order = models.IntegerField(default=0)
    created_at = models.DateTimeField()
    updated_at = models.DateTimeField(null=True, blank=True)
    # The notas a month (docs/11 §11.3); null: no limit
    max_fiscal_documents = models.IntegerField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(price__gte=0), name="ck_plan_price"),
            models.CheckConstraint(condition=Q(max_users__isnull=True) | Q(max_users__gte=1), name="ck_plan_max_users"),
            models.CheckConstraint(
                condition=Q(max_stores__isnull=True) | Q(max_stores__gte=1), name="ck_plan_max_stores"
            ),
            models.CheckConstraint(
                condition=Q(max_fiscal_documents__isnull=True) | Q(max_fiscal_documents__gte=1),
                name="ck_plan_max_fiscal_documents",
            ),
            models.CheckConstraint(condition=Q(is_default=False) | Q(active=True, public=True), name="ck_plan_default"),
            models.UniqueConstraint(fields=["is_default"], condition=Q(is_default=True), name="uq_plan_default"),
        ]

    def __str__(self):
        return self.name


STATUSES = ("trialing", "active", "past_due", "read_only", "canceled")


class Subscription(models.Model):
    company = models.OneToOneField("accounts.Company", models.CASCADE, primary_key=True, related_name="subscription")
    plan = models.ForeignKey(Plan, models.PROTECT, related_name="+")
    status = models.CharField(max_length=20)
    trial_ends_at = models.DateTimeField(null=True, blank=True)
    period_start = models.DateTimeField(null=True, blank=True)
    period_end = models.DateTimeField(null=True, blank=True)
    next_plan = models.ForeignKey(Plan, models.PROTECT, null=True, blank=True, related_name="+")
    last_paid_at = models.DateTimeField(null=True, blank=True)
    # A discount of the operator on the invoices of the months that start before discount_until
    discount_percent = models.DecimalField(max_digits=5, decimal_places=2, null=True, blank=True)
    discount_until = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField()
    updated_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=Q(discount_percent__isnull=True) | Q(discount_percent__gt=0, discount_percent__lte=100),
                name="ck_subscription_discount",
            ),
            models.CheckConstraint(condition=Q(status__in=STATUSES), name="ck_subscription_status"),
        ]
        indexes = [models.Index(fields=["status"], name="ix_subscription_status")]

    def __str__(self):
        return f"{self.company_id} {self.status}"


class Counter(models.Model):
    """A global numbering (the invoices): the row is locked while a number is taken"""

    name = models.CharField(max_length=50, primary_key=True)
    value = models.BigIntegerField(default=0)

    def __str__(self):
        return f"{self.name} {self.value}"


class Invoice(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    number = models.BigIntegerField(unique=True)
    # The company may be deleted later: its invoices stay
    company_id = models.CharField(max_length=14)
    company_name = models.CharField(max_length=255)
    plan = models.ForeignKey(Plan, models.PROTECT, related_name="+")
    period_start = models.DateTimeField()
    period_end = models.DateTimeField()
    amount = money()
    discount = money(default=0)
    credit_applied = money(default=0)
    total = money()
    refunded = money(default=0)
    paid_amount = money(null=True, blank=True)
    # open, paid, void, refunded
    status = models.CharField(max_length=20)
    due_at = models.DateTimeField()
    paid_at = models.DateTimeField(null=True, blank=True)
    payment_method = models.CharField(max_length=30, null=True, blank=True)
    mp_payment_id = models.CharField(max_length=50, null=True, blank=True)
    pending_payment_id = models.CharField(max_length=30, null=True, blank=True)
    note = models.CharField(max_length=500, null=True, blank=True)
    due_soon_sent_at = models.DateTimeField(null=True, blank=True)
    overdue_sent_at = models.DateTimeField(null=True, blank=True)
    read_only_sent_at = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField()
    updated_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=Q(status__in=("open", "paid", "void", "refunded")), name="ck_invoice_status"
            ),
            models.CheckConstraint(
                condition=Q(amount__gte=0, discount__gte=0, credit_applied__gte=0, total__gte=0, refunded__gte=0),
                name="ck_invoice_amounts",
            ),
            models.UniqueConstraint(
                fields=["company_id", "period_start"],
                condition=Q(status__in=("open", "paid")),
                name="uq_invoice_period",
            ),
        ]
        indexes = [
            models.Index(fields=["company_id", "period_start"], name="ix_invoice_company_id"),
            models.Index(fields=["status", "due_at"], name="ix_invoice_status"),
            models.Index(fields=["mp_payment_id"], name="ix_invoice_mp_payment_id"),
        ]

    def __str__(self):
        return f"{self.number} {self.company_id}"


class InvoiceRefund(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    invoice = models.ForeignKey(Invoice, models.CASCADE, related_name="refunds")
    amount = money()
    reason = models.CharField(max_length=500)
    mp_refund_id = models.CharField(max_length=50, null=True, blank=True)
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    created_at = models.DateTimeField()

    class Meta:
        constraints = [models.CheckConstraint(condition=Q(amount__gt=0), name="ck_invoice_refund_amount")]

    def __str__(self):
        return f"{self.invoice_id} {self.amount}"


class CompanyCredit(models.Model):
    """A credit granted (positive) or taken by an invoice (negative)"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    company_id = models.CharField(max_length=14, db_index=True)
    amount = money()
    invoice = models.ForeignKey(Invoice, models.CASCADE, null=True, blank=True, related_name="+")
    reason = models.CharField(max_length=500, null=True, blank=True)
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    created_at = models.DateTimeField()

    class Meta:
        constraints = [models.CheckConstraint(condition=~Q(amount=0), name="ck_company_credit_amount")]

    def __str__(self):
        return f"{self.company_id} {self.amount}"


class PaymentEvent(models.Model):
    """A notification of the payment provider, kept once"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    provider = models.CharField(max_length=30)
    external_id = models.CharField(max_length=100)
    topic = models.CharField(max_length=50)
    resource_id = models.CharField(max_length=100, null=True, blank=True)
    payload = models.JSONField()
    received_at = models.DateTimeField()
    processed_at = models.DateTimeField(null=True, blank=True)
    error = models.TextField(null=True, blank=True)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["provider", "external_id"], name="uq_payment_event_external_id")]

    def __str__(self):
        return f"{self.provider} {self.external_id}"
