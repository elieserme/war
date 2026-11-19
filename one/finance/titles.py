"""
Titles (accounts receivable and payable) and transfers between accounts, as the Go API's
finance/finance.go: the status of a title follows its installments (docs/04 §11.6); the titles
of sales and purchase receipts are made by them (sourceType).
"""

from django.db.models import Exists, OuterRef

from core import documents, problems
from core.hooks import NoHooks
from core.http import date_param, flag
from core.json import scaled
from core.spec import NOT_BLANK, NOT_NULL, Child, Dec, F, Kind, Mode, Spec, decimal_min, digits, max_len, pattern, typed
from core.text import sao_paulo_today
from finance import models, service
from finance.service import CREDIT, DEBIT, Due, cents
from registers.models import Partner, Store

MONEY = (NOT_NULL, decimal_min("0", False), digits(13, 2))
AMOUNTS = ("paidAmount", "interestAmount", "fineAmount", "discountAmount", "feeAmount")


def from_document(title) -> problems.Problem:
    return problems.conflict(
        "source_document",
        f"O título {title.get('code')} é de um documento ({title.get('sourceType')}): mude o documento.",
    )


def has_settlements(title) -> bool:
    return any(cents(row.get("paidAmount")) > 0 for row in title.children["installments"])


def require(tx, model, id_, field: str, message: str) -> None:
    """422 on field when the id is given and the company has no such row"""
    if id_ is not None and not model.objects.of(tx.tenant).filter(id=id_).exists():
        raise problems.invalid(field, message)


def fresh(due: Due) -> dict:
    """A new installment of the body (the API gives its id)"""
    return service.installment(due, None, with_id=False)


class TitleHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """A manual title gives its installments, or a paymentTermId (with firstDueDate) to split
        the total; it changes only while open and without settlements"""
        if existing is not None:
            documents.require_editable(existing, "open")
            if existing.get("sourceType") != "manual":
                raise from_document(existing)
        elif documents.number(tx, record, "financial_title"):
            record.set("status", "open")
            record.set("sourceType", "manual")
            for name in ("sourceId", "cancelledAt", "cancelReason"):
                record.set(name, None)
        record.set("paidAmount", service.ZERO)
        rows = record.children["installments"]
        for row in rows:
            for name in AMOUNTS:
                row[name] = service.ZERO
            row["status"] = "open"
            row["paidAt"] = None
        kind = "income" if record.get("kind") == "receivable" else "expense"
        service.require_category(tx, record.get("categoryId"), kind, "categoryId")
        require(tx, Partner, record.get("partnerId"), "partnerId", "Parceiro não encontrado.")
        require(tx, models.CostCenter, record.get("costCenterId"), "costCenterId", "Centro de custo não encontrado.")
        require(tx, Store, record.get("storeId"), "storeId", "Loja não encontrada.")
        if existing is not None and has_settlements(existing):
            raise problems.conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.")
        issue = record.get("issueDate") or sao_paulo_today()
        if record.get("competenceDate") is None:
            record.set("competenceDate", issue)
        term = typed(record.body, "paymentTermId", Kind.UUID)
        first = typed(record.body, "firstDueDate", Kind.DATE) or issue
        total = cents(record.get("totalAmount"))
        if term is not None:
            terms, found = service.term_installments(tx, term)
            if not found:
                raise problems.invalid("paymentTermId", "Condição de pagamento não encontrada.")
            record.children["installments"] = [fresh(d) for d in service.split(total, terms, first)]
        elif not rows:
            record.children["installments"] = [fresh(Due(first, total))]
        else:
            given = sum((cents(row.get("amount")) for row in rows), service.ZERO)
            if given != total:
                raise problems.invalid(
                    "installments", f"A soma das parcelas ({service.plain(given)}) deve ser igual ao total."
                )
            rows.sort(key=lambda row: row.get("dueDate"))
        service.number_installments(record)

    def before_delete(self, tx, record):
        if record.get("sourceType") != "manual":
            raise from_document(record)
        documents.require_editable(record, "open")
        if has_settlements(record):
            raise problems.conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.")

    def present(self, caller, record, view):
        """remaining and overdue on each installment"""
        today = sao_paulo_today()
        for row, item in zip(record.children["installments"], view.get("installments", []), strict=False):
            value = row.get("amount")
            item["remaining"] = scaled(cents(value) - cents(row.get("paidAmount")), 2) if value is not None else None
            due = row.get("dueDate")
            item["overdue"] = row.get("status") in ("open", "partial") and due is not None and due < today

    def filter(self, origin, queryset, tenant):
        """Titles with an installment in the dates (or overdue)"""
        start, end, overdue = date_param(origin, "dueFrom"), date_param(origin, "dueTo"), flag(origin, "overdue")
        if start is None and end is None and not overdue:
            return queryset
        rows = models.FinancialInstallment.objects.of(tenant).filter(title_id=OuterRef("pk"))
        if start is not None:
            rows = rows.filter(due_date__gte=start)
        if end is not None:
            rows = rows.filter(due_date__lte=end)
        if overdue:
            rows = rows.filter(due_date__lt=sao_paulo_today(), status__in=("open", "partial"))
        return queryset.filter(Exists(rows))


STATUS = ("open", "partial", "paid", "cancelled")

TITLE = Spec(
    entity="FinancialTitle",
    model=models.FinancialTitle,
    permission="financial_titles",
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # TIT-000001
        F("code").in_(Mode.READ_ONLY),
        F("kind").with_(NOT_NULL, pattern("receivable|payable")),
        F("partnerId", Kind.UUID, attr="partner_id"),
        F("description").with_(NOT_BLANK, max_len(255)),
        F("categoryId", Kind.UUID, attr="category_id").with_(NOT_NULL),
        F("costCenterId", Kind.UUID, attr="cost_center_id"),
        F("storeId", Kind.UUID, attr="store_id"),
        F("issueDate", Kind.DATE).today(),
        # Accrual date (DRE); the issue date when not given
        F("competenceDate", Kind.DATE),
        Dec("totalAmount", 2).with_(*MONEY),
        Dec("paidAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        # open, partial, paid or cancelled
        F("status").in_(Mode.READ_ONLY).of(*STATUS).or_("open"),
        F("documentNumber").with_(max_len(60)),
        # manual, sales_order, purchase_receipt or service_order
        F("sourceType").in_(Mode.READ_ONLY).or_("manual"),
        F("sourceId", Kind.UUID).in_(Mode.READ_ONLY),
        F("notes").with_(max_len(5000)),
        F("cancelledAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelReason").in_(Mode.READ_ONLY),
    ],
    # Instead of the installments the body may give paymentTermId (and firstDueDate) to split the
    # total by the term
    inputs=[F("paymentTermId", Kind.UUID), F("firstDueDate", Kind.DATE)],
    children=[
        Child(
            "installments",
            models.FinancialInstallment,
            "title",
            [
                F("installmentNumber", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("installmentsCount", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("dueDate", Kind.DATE).with_(NOT_NULL),
                Dec("amount", 2).with_(*MONEY),
                # Principal settled so far (with what the discounts waived)
                Dec("paidAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
                Dec("interestAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
                Dec("fineAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
                Dec("discountAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
                # Card fee of a sale
                Dec("feeAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
                # open, partial, paid or cancelled; overdue is computed
                F("status").in_(Mode.READ_ONLY).of(*STATUS).or_("open"),
                F("paymentMethodId", Kind.UUID, attr="payment_method_id"),
                F("paidAt", Kind.DATE).in_(Mode.READ_ONLY),
                F("barCode").with_(max_len(100)),
                F("pixCopyPaste").with_(max_len(1000)),
            ],
            order=("installment_number", "id"),
            rules=(max_len(48),),
        )
    ],
    search=["code", "description", "documentNumber"],
    extra=["dueFrom", "dueTo", "overdue"],
    hooks=TitleHooks(),
)


class TransferHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if existing is not None:
            raise problems.conflict("immutable", "Uma transferência não é alterada: exclua-a e faça outra.")
        origin, target = record.get("fromAccountId"), record.get("toAccountId")
        service.require_account(tx, origin, "fromAccountId")
        service.require_account(tx, target, "toAccountId")
        if origin == target:
            raise problems.invalid("toAccountId", "O destino deve ser outra conta.")
        day = record.get("transferDate")
        if day is not None and day > sao_paulo_today():
            raise problems.invalid("transferDate", "A data não pode ser futura.")

    def after_create(self, tx, record):
        """The debit of the origin and the credit of the destination"""
        description = (record.get("description") or "").strip() or "Transferência"
        day = record.get("transferDate") or sao_paulo_today()
        for side, direction in (("fromAccountId", DEBIT), ("toAccountId", CREDIT)):
            t = service.new_transaction(
                record.get(side),
                direction,
                record.get("amount"),
                "transfer",
                description,
                transaction_date=day,
                transfer_id=record.id,
            )
            service.post(tx, t)

    def before_delete(self, tx, record):
        """Deleting a transfer reverses both sides"""
        rows = models.FinancialTransaction.objects.of(tx.tenant).filter(
            transfer_id=record.id, kind="transfer", reversed_at__isnull=True
        )
        for id_ in rows.order_by("id").values_list("id", flat=True):
            original = service.lock_transaction(tx, id_)
            if original is not None:
                service.reverse(tx, original)


TRANSFER = Spec(
    entity="FinancialTransfer",
    model=models.FinancialTransfer,
    permission="financial_transfers",
    fields=[
        F("fromAccountId", Kind.UUID, attr="from_account_id").with_(NOT_NULL),
        F("toAccountId", Kind.UUID, attr="to_account_id").with_(NOT_NULL),
        Dec("amount", 2).with_(*MONEY),
        F("transferDate", Kind.DATE).today(),
        F("description").with_(max_len(255)),
    ],
    search=["description"],
    hooks=TransferHooks(),
)
