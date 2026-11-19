"""The registers of the finance, as the Go API's finance/finance.go (cost centers, accounts, categories)"""

from decimal import Decimal

from core import problems
from core.hooks import NoHooks
from core.spec import NOT_BLANK, NOT_NULL, Dec, F, Kind, Mode, Spec, digits, max_len, pattern
from finance import models
from registers.models import Store

COST_CENTER = Spec(
    entity="CostCenter",
    model=models.CostCenter,
    permission="cost_centers",
    fields=[
        F("code").with_(max_len(50)),
        F("name").with_(NOT_BLANK, max_len(255)),
        F("active", Kind.BOOL).value(True),
    ],
    search=["code", "name"],
)


def has_transactions(tenant: str, account) -> bool:
    """The account has financial transactions"""
    from finance.service import has_transactions as of

    return of(tenant, account)


def cents(value) -> Decimal:
    return Decimal(value or 0).quantize(Decimal("0.01"))


class AccountHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """The current balance starts at the opening balance and moves with the transactions;
        the opening balance changes only while the account has none"""
        store = record.get("storeId")
        if store is not None and not Store.objects.of(tx.tenant).filter(id=store).exists():
            raise problems.invalid("storeId", "Loja não encontrada.")
        opening = cents(record.get("openingBalance"))
        record.set("openingBalance", opening)
        if existing is None:
            record.set("currentBalance", opening)
            return
        was = cents(existing.get("openingBalance"))
        if opening != was and has_transactions(tx.tenant, existing.id):
            raise problems.invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.")
        record.set("currentBalance", cents(cents(existing.get("currentBalance")) + opening - was))


ACCOUNT = Spec(
    entity="FinancialAccount",
    model=models.FinancialAccount,
    permission="financial_accounts",
    fields=[
        F("name").with_(NOT_BLANK, max_len(255)),
        F("kind").with_(NOT_NULL, pattern("|".join(models.ACCOUNT_KINDS))),
        # The store of the account (the cash of a store)
        F("storeId", Kind.UUID, attr="store_id"),
        # COMPE code of the bank
        F("bankCode").with_(pattern("[0-9]{3}")),
        F("bankName").with_(max_len(255)),
        F("agency").with_(max_len(20)),
        F("accountNumber").with_(max_len(30)),
        F("pixKey").with_(max_len(255)),
        Dec("openingBalance", 2).with_(digits(13, 2)).value("0.00"),
        F("openingDate", Kind.DATE).today(),
        # Kept by the financial transactions; the statement is its history
        Dec("currentBalance", 2).in_(Mode.DERIVED).value("0.00"),
        F("color").with_(pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})")),
        F("active", Kind.BOOL).value(True),
    ],
    search=["name", "bankName"],
    hooks=AccountHooks(),
)


class CategoryHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """The parent has the same kind; a category is never under itself"""
        record.set("isSystem", existing is not None and bool(existing.get("isSystem")))
        parent = record.get("parentId")
        if parent is None:
            return
        found = models.FinancialCategory.objects.of(tx.tenant).filter(id=parent).first()
        if found is None:
            raise problems.invalid("parentId", "Categoria pai não encontrada.")
        if found.kind != record.get("kind"):
            raise problems.invalid("parentId", "A categoria pai deve ser do mesmo tipo.")
        each = parent
        while each is not None:
            if record.id is not None and each == record.id:
                raise problems.invalid("parentId", "A categoria não pode ficar abaixo dela mesma.")
            each = (
                models.FinancialCategory.objects.of(tx.tenant)
                .filter(id=each)
                .values_list("parent_id", flat=True)
                .first()
            )

    def before_delete(self, tx, record):
        if record.get("isSystem"):
            raise problems.conflict("system_record", "As categorias padrão não podem ser excluídas.")


CATEGORY = Spec(
    entity="FinancialCategory",
    model=models.FinancialCategory,
    permission="financial_categories",
    fields=[
        # The API checks it exists and has the same kind
        F("parentId", Kind.UUID, attr="parent_id"),
        # '1.01'
        F("code").with_(max_len(50)),
        F("name").with_(NOT_BLANK, max_len(255)),
        F("kind").with_(NOT_NULL, pattern("income|expense")),
        F("dreGroup").with_(pattern("|".join(models.DRE_GROUPS))),
        # The categories of the seed (docs/02 §11): they cannot be deleted
        F("isSystem", Kind.BOOL).in_(Mode.READ_ONLY).value(False),
        F("active", Kind.BOOL).value(True),
    ],
    search=["code", "name"],
    hooks=CategoryHooks(),
)
