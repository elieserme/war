"""The service orders (docs/04 §9): equipments left for a service, its parts and labor"""

from django.contrib.postgres.fields import ArrayField
from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.models import TenantModel

STATUSES = (
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
    "completed",
    "delivered",
    "cancelled",
)
PRIORITIES = ("low", "normal", "high", "urgent")
LOCATIONS = ("in_store", "on_site", "remote")
APPROVALS = ("pending", "approved", "rejected")
# The kinds of a question of the opening: a free text, Sim or Não, one of the options
ANSWER_TYPES = ("text", "yes_no", "choice")


def money(places: int = 2, **options):
    return MoneyField(max_digits=15, decimal_places=places, default_currency="BRL", **options)


class ServiceOrder(TenantModel):
    number = models.BigIntegerField()
    code = models.CharField(max_length=30)
    status = models.CharField(max_length=20, default="open")
    priority = models.CharField(max_length=10, default="normal")
    customer = models.ForeignKey("registers.Partner", models.PROTECT, related_name="+")
    contact_name = models.CharField(max_length=255, null=True, blank=True)
    contact_phone = models.CharField(max_length=20, null=True, blank=True)
    store = models.ForeignKey("registers.Store", models.PROTECT, related_name="+")
    warehouse = models.ForeignKey("registers.Warehouse", models.PROTECT, related_name="+")
    technician = models.ForeignKey("accounts.User", models.PROTECT, null=True, blank=True, related_name="+")
    attendant = models.ForeignKey("accounts.User", models.PROTECT, null=True, blank=True, related_name="+")
    service_location = models.CharField(max_length=10, default="in_store")
    service_address = models.JSONField(null=True, blank=True)
    opened_at = models.DateTimeField()
    promised_at = models.DateTimeField(null=True, blank=True)
    started_at = models.DateTimeField(null=True, blank=True)
    completed_at = models.DateTimeField(null=True, blank=True)
    delivered_at = models.DateTimeField(null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    cancel_reason = models.CharField(max_length=1000, null=True, blank=True)
    # Opened at a counter without connection (the desktop, docs/12 §4.3)
    offline_at = models.DateTimeField(null=True, blank=True)
    reported_issue = models.CharField(max_length=5000)
    diagnosis = models.CharField(max_length=5000, null=True, blank=True)
    solution = models.CharField(max_length=5000, null=True, blank=True)
    internal_notes = models.CharField(max_length=5000, null=True, blank=True)
    customer_notes = models.CharField(max_length=5000, null=True, blank=True)
    approval_status = models.CharField(max_length=10, null=True, blank=True)
    approved_at = models.DateTimeField(null=True, blank=True)
    approved_by_name = models.CharField(max_length=255, null=True, blank=True)
    approval_channel = models.CharField(max_length=20, null=True, blank=True)
    warranty_days = models.IntegerField(default=90)
    warranty_until = models.DateField(null=True, blank=True)
    subtotal_products = money(default=0)
    subtotal_services = money(default=0)
    discount_amount = money(default=0)
    other_amount = money(default=0)
    total = money(default=0)
    paid_amount = money(default=0)
    stock_reserved = models.BooleanField(default=False)
    customer_signature_path = models.CharField(max_length=255, null=True, blank=True)
    technician_signature_path = models.CharField(max_length=255, null=True, blank=True)
    sales_order = models.ForeignKey("sales.SalesOrder", models.SET_NULL, null=True, blank=True, related_name="+")
    payment_term = models.ForeignKey("registers.PaymentTerm", models.PROTECT, null=True, blank=True, related_name="+")

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_service_order_number"),
            models.CheckConstraint(condition=Q(status__in=STATUSES), name="ck_service_order_status"),
            models.CheckConstraint(condition=Q(priority__in=PRIORITIES), name="ck_service_order_priority"),
            models.CheckConstraint(
                condition=Q(service_location__in=LOCATIONS), name="ck_service_order_service_location"
            ),
            models.CheckConstraint(
                condition=Q(approval_status__isnull=True) | Q(approval_status__in=APPROVALS),
                name="ck_service_order_approval_status",
            ),
        ]
        indexes = [
            models.Index(fields=["tenant", "status"], name="ix_service_order_status"),
            models.Index(fields=["tenant", "updated_at", "id"], name="ix_service_order_sync"),
        ]

    def __str__(self):
        return self.code


class ServiceOrderEquipment(TenantModel):
    service_order = models.ForeignKey(ServiceOrder, models.CASCADE, related_name="equipments")
    equipment_type = models.CharField(max_length=100)
    brand = models.CharField(max_length=100, null=True, blank=True)
    model = models.CharField(max_length=100, null=True, blank=True)
    serial_number = models.CharField(max_length=100, null=True, blank=True)
    imei = models.CharField(max_length=20, null=True, blank=True)
    accessories = models.CharField(max_length=1000, null=True, blank=True)
    condition = models.CharField(max_length=1000, null=True, blank=True)
    password_hint = models.CharField(max_length=255, null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)

    def __str__(self):
        return " ".join(x for x in (self.equipment_type, self.brand, self.model) if x)


class ServiceOrderItem(TenantModel):
    service_order = models.ForeignKey(ServiceOrder, models.CASCADE, related_name="items")
    line = models.SmallIntegerField()
    kind = models.CharField(max_length=10)
    product = models.ForeignKey("registers.Product", models.PROTECT, related_name="+")
    description = models.CharField(max_length=255)
    # The código de tributação nacional of the service when the item was saved (docs/11 §11.2)
    service_code = models.CharField(max_length=10, null=True, blank=True)
    quantity = models.DecimalField(max_digits=15, decimal_places=4)
    unit_price = money()
    discount_amount = money(default=0)
    total = money(default=0)
    unit_cost = money(4, default=0)
    technician = models.ForeignKey("accounts.User", models.PROTECT, null=True, blank=True, related_name="+")
    stock_applied = models.BooleanField(default=False)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(kind__in=("product", "service")), name="ck_service_order_item_kind")
        ]

    def __str__(self):
        return f"{self.line}: {self.description} × {self.quantity}"


class ServiceOrderPayment(TenantModel):
    """A payment of the delivery (docs/11 §11.1), as the payments of a sale: kept for the NF-e
    of the parts"""

    service_order = models.ForeignKey(ServiceOrder, models.CASCADE, related_name="payments")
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


class ServiceOrderStatusHistory(TenantModel):
    """A change of status: written by the actions, never changed"""

    service_order = models.ForeignKey(ServiceOrder, models.CASCADE, related_name="history")
    from_status = models.CharField(max_length=20, null=True, blank=True)
    to_status = models.CharField(max_length=20)
    notes = models.CharField(max_length=1000, null=True, blank=True)
    changed_at = models.DateTimeField()

    def __str__(self):
        return f"{self.from_status or '—'} → {self.to_status}"


class ServiceOrderQuestion(TenantModel):
    """A question of the questionnaire of the opening of the orders (docs/04 §11.4), of the company"""

    question = models.CharField(max_length=500)
    answer_type = models.CharField(max_length=10, default="text")
    # The options of a choice (2 to 20); empty for the other types
    options = ArrayField(models.TextField(), default=list, blank=True)
    required = models.BooleanField(default=False)
    # The order of the questionnaire (then the id)
    position = models.SmallIntegerField(default=0)
    active = models.BooleanField(default=True)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=Q(answer_type__in=ANSWER_TYPES), name="ck_service_order_question_answer_type"
            )
        ]
        indexes = [models.Index(fields=["tenant", "position"], name="ix_service_order_question_position")]

    def __str__(self):
        return self.question


class ServiceOrderAnswer(TenantModel):
    """The answer of an order to a question, with the text and the type of the question when it was
    answered: a question changed or deactivated later leaves the order as it was. A question with
    answers is not deleted (PROTECT: 409)"""

    service_order = models.ForeignKey(ServiceOrder, models.CASCADE, related_name="answers")
    line = models.SmallIntegerField()
    question = models.ForeignKey(ServiceOrderQuestion, models.PROTECT, related_name="+")
    # The text of the question (the column "question" of the Go API)
    question_text = models.CharField(max_length=500)
    answer_type = models.CharField(max_length=10)
    answer = models.CharField(max_length=2000)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=Q(answer_type__in=ANSWER_TYPES), name="ck_service_order_answer_answer_type"
            )
        ]

    def __str__(self):
        return f"{self.line}: {self.question_text} {self.answer}"
