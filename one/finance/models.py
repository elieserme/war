"""The finance (docs/03 §9): cost centers, the cash and bank accounts and the chart of accounts"""

from django.db import models
from djmoney.models.fields import MoneyField

from core.models import TenantModel, TenantQuerySet

ACCOUNT_KINDS = ("cash", "checking", "savings", "digital_wallet", "card_receivables", "investment")
DRE_GROUPS = (
    "gross_revenue",
    "deductions",
    "cogs",
    "operating_expenses",
    "financial_income",
    "financial_expenses",
    "other",
)


class CostCenter(TenantModel):
    code = models.CharField(max_length=50, null=True, blank=True)
    name = models.CharField(max_length=255)
    active = models.BooleanField(default=True)

    def __str__(self):
        return self.name


class FinancialAccount(TenantModel):
    """A cash or bank account: the current balance moves with the financial transactions"""

    name = models.CharField(max_length=255)
    kind = models.CharField(max_length=30)
    store = models.ForeignKey("registers.Store", models.PROTECT, null=True, blank=True, related_name="+")
    bank_code = models.CharField(max_length=3, null=True, blank=True)
    bank_name = models.CharField(max_length=255, null=True, blank=True)
    agency = models.CharField(max_length=20, null=True, blank=True)
    account_number = models.CharField(max_length=30, null=True, blank=True)
    pix_key = models.CharField(max_length=255, null=True, blank=True)
    opening_balance = MoneyField(max_digits=15, decimal_places=2, default=0, default_currency="BRL")
    opening_date = models.DateField()
    current_balance = MoneyField(max_digits=15, decimal_places=2, default=0, default_currency="BRL")
    color = models.CharField(max_length=7, null=True, blank=True)
    active = models.BooleanField(default=True)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=models.Q(kind__in=ACCOUNT_KINDS), name="ck_financial_account_kind")
        ]

    def __str__(self):
        return self.name


class FinancialCategory(TenantModel):
    """A category of the chart of accounts: income or expense, in a tree of the same kind"""

    parent = models.ForeignKey("self", models.PROTECT, null=True, blank=True, related_name="children")
    code = models.CharField(max_length=50, null=True, blank=True)
    name = models.CharField(max_length=255)
    kind = models.CharField(max_length=20)
    dre_group = models.CharField(max_length=30, null=True, blank=True)
    is_system = models.BooleanField(default=False)
    active = models.BooleanField(default=True)

    class Meta:
        verbose_name_plural = "financial categories"
        constraints = [
            models.CheckConstraint(
                condition=models.Q(kind__in=("income", "expense")), name="ck_financial_category_kind"
            ),
            models.CheckConstraint(
                condition=models.Q(dre_group__isnull=True) | models.Q(dre_group__in=DRE_GROUPS),
                name="ck_financial_category_dre_group",
            ),
        ]

    def __str__(self):
        return f"{self.code} {self.name}" if self.code else self.name


def money(**options):
    return MoneyField(max_digits=15, decimal_places=2, default_currency="BRL", **options)


STATUSES = ("open", "partial", "paid", "cancelled")
TRANSACTION_KINDS = (
    "settlement",
    "manual",
    "transfer",
    "cash_opening",
    "cash_withdrawal",
    "cash_supply",
    "cash_closing_adjustment",
    "fee",
    "reversal",
)


class FinancialTitle(TenantModel):
    """What is owed: a receivable (a customer owes the company) or a payable (the company owes a
    supplier), by hand or made by a document (sourceType, sourceId)"""

    number = models.BigIntegerField()
    code = models.CharField(max_length=30)
    kind = models.CharField(max_length=10)
    partner = models.ForeignKey("registers.Partner", models.PROTECT, null=True, blank=True, related_name="+")
    description = models.CharField(max_length=255)
    category = models.ForeignKey(FinancialCategory, models.PROTECT, related_name="+")
    cost_center = models.ForeignKey(CostCenter, models.PROTECT, null=True, blank=True, related_name="+")
    store = models.ForeignKey("registers.Store", models.PROTECT, null=True, blank=True, related_name="+")
    issue_date = models.DateField()
    competence_date = models.DateField()
    total_amount = money()
    paid_amount = money(default=0)
    status = models.CharField(max_length=10, default="open")
    document_number = models.CharField(max_length=60, null=True, blank=True)
    source_type = models.CharField(max_length=20, default="manual")
    source_id = models.UUIDField(null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    cancel_reason = models.CharField(max_length=1000, null=True, blank=True)

    class Meta:
        indexes = [models.Index(fields=["tenant", "source_type", "source_id"], name="ix_financial_title_source")]
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_financial_title_number"),
            models.CheckConstraint(
                condition=models.Q(kind__in=("receivable", "payable")), name="ck_financial_title_kind"
            ),
            models.CheckConstraint(condition=models.Q(status__in=STATUSES), name="ck_financial_title_status"),
        ]

    def __str__(self):
        return self.code


class FinancialInstallment(TenantModel):
    """A part of a title: its due date and amount; paid_amount grows with each settlement"""

    title = models.ForeignKey(FinancialTitle, models.CASCADE, related_name="installments")
    installment_number = models.SmallIntegerField()
    installments_count = models.SmallIntegerField()
    due_date = models.DateField()
    amount = money()
    paid_amount = money(default=0)
    interest_amount = money(default=0)
    fine_amount = money(default=0)
    discount_amount = money(default=0)
    fee_amount = money(default=0)
    status = models.CharField(max_length=10, default="open")
    payment_method = models.ForeignKey(
        "registers.PaymentMethod", models.PROTECT, null=True, blank=True, related_name="+"
    )
    paid_at = models.DateField(null=True, blank=True)
    bar_code = models.CharField(max_length=100, null=True, blank=True)
    pix_copy_paste = models.CharField(max_length=1000, null=True, blank=True)

    class Meta:
        indexes = [models.Index(fields=["tenant", "due_date"], name="ix_financial_installment_due")]
        constraints = [
            models.CheckConstraint(condition=models.Q(status__in=STATUSES), name="ck_financial_installment_status")
        ]

    def __str__(self):
        return f"{self.title_id} {self.installment_number}/{self.installments_count}"


class CashSession(TenantModel):
    """The cash drawer of an operator in a store, from its opening to its closing"""

    store = models.ForeignKey("registers.Store", models.PROTECT, related_name="+")
    financial_account = models.ForeignKey(FinancialAccount, models.PROTECT, related_name="+")
    operator = models.ForeignKey("accounts.User", models.PROTECT, related_name="+")
    status = models.CharField(max_length=10, default="open")
    opened_at = models.DateTimeField()
    opening_amount = money(default=0)
    closed_at = models.DateTimeField(null=True, blank=True)
    closing_amount_declared = money(null=True, blank=True)
    closing_amount_expected = money(null=True, blank=True)
    difference = money(null=True, blank=True)
    closing_summary = models.JSONField(null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)
    # The cash of the sales made offline that arrived after the closing (docs/13 §3.3)
    late_cash = money(default=0)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=models.Q(status__in=("open", "closed")), name="ck_cash_session_status"),
            models.UniqueConstraint(
                fields=["tenant", "operator", "store"],
                condition=models.Q(status="open"),
                name="uq_cash_session_open",
            ),
        ]

    def __str__(self):
        return f"{self.operator_id} @ {self.store_id} ({self.status})"


class FinancialTransfer(TenantModel):
    """A transfer between accounts: its debit and credit are transactions"""

    from_account = models.ForeignKey(FinancialAccount, models.PROTECT, related_name="+")
    to_account = models.ForeignKey(FinancialAccount, models.PROTECT, related_name="+")
    amount = money()
    transfer_date = models.DateField()
    description = models.CharField(max_length=255, null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=~models.Q(from_account=models.F("to_account")), name="ck_financial_transfer_accounts"
            )
        ]

    def __str__(self):
        return f"{self.from_account_id} → {self.to_account_id}: {self.amount}"


class FinancialTransaction(models.Model):
    """Money in (credit) or out (debit) of an account; never changed, only marked reversed"""

    id = models.UUIDField(primary_key=True, editable=False)
    tenant = models.ForeignKey("accounts.Company", models.CASCADE, related_name="+", db_index=False)
    created_at = models.DateTimeField()
    created_by = models.UUIDField(null=True, blank=True)
    account = models.ForeignKey(FinancialAccount, models.PROTECT, related_name="transactions")
    direction = models.CharField(max_length=6)
    amount = money()
    transaction_date = models.DateField()
    description = models.CharField(max_length=255)
    category = models.ForeignKey(FinancialCategory, models.PROTECT, null=True, blank=True, related_name="+")
    cost_center = models.ForeignKey(CostCenter, models.PROTECT, null=True, blank=True, related_name="+")
    partner = models.ForeignKey("registers.Partner", models.PROTECT, null=True, blank=True, related_name="+")
    installment = models.ForeignKey(
        FinancialInstallment, models.PROTECT, null=True, blank=True, related_name="transactions"
    )
    principal_amount = money(null=True, blank=True)
    interest_amount = money(null=True, blank=True)
    fine_amount = money(null=True, blank=True)
    discount_amount = money(null=True, blank=True)
    # No FK: a deleted transfer keeps its transactions (and their reversals)
    transfer_id = models.UUIDField(null=True, blank=True)
    cash_session = models.ForeignKey(CashSession, models.PROTECT, null=True, blank=True, related_name="transactions")
    kind = models.CharField(max_length=30)
    reversal_of = models.ForeignKey("self", models.PROTECT, null=True, blank=True, related_name="+")
    reversed_at = models.DateTimeField(null=True, blank=True)
    reconciled = models.BooleanField(default=False)
    balance_after = money()

    objects = TenantQuerySet.as_manager()

    class Meta:
        indexes = [
            models.Index(fields=["tenant", "account", "transaction_date"], name="ix_financial_tx_account"),
            models.Index(fields=["tenant", "installment"], name="ix_financial_tx_installment"),
        ]
        constraints = [
            models.CheckConstraint(
                condition=models.Q(direction__in=("credit", "debit")), name="ck_financial_transaction_direction"
            ),
            models.CheckConstraint(
                condition=models.Q(kind__in=TRANSACTION_KINDS), name="ck_financial_transaction_kind"
            ),
        ]

    def __str__(self):
        return f"{self.direction} {self.amount} {self.kind}"
