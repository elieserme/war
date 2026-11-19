"""
The only way money moves (docs/04 §11.6), as the Go API's finance/service.go: every transaction
locks its account until the commit of the caller's transaction, keeps its current balance and
records the balance after it. Titles, installments and their settlements and reversals go
through the record of the title, so its history has every change.

    financial_title        what is owed: receivable or payable, by hand or by a document
    financial_installment  the parts of a title (split, split_monthly); paidAmount grows with
                           each settlement
    financial_transaction  money in (credit) or out (debit) of an account: a settlement, a
                           transfer, a cash movement, a card fee, a manual entry or a reversal
    financial_account      current_balance is the sum of its transactions, kept by post

A transaction is never changed or deleted, only marked reversed: a mistake is undone by its
reversal (the same amount the other way), which also takes a settlement back from its
installment.
"""

from __future__ import annotations

import calendar
from dataclasses import dataclass
from datetime import date, timedelta
from decimal import ROUND_DOWN, ROUND_HALF_UP, Decimal
from uuid import UUID

from djmoney.money import Money

from core import documents, problems, resources
from core.ids import new_id
from core.json import instant, scaled
from core.text import sao_paulo_today
from finance.models import FinancialAccount, FinancialCategory, FinancialInstallment, FinancialTransaction

# Codes of the seeded chart of accounts (docs/02 §11)
SALES_CATEGORY = "1.01"
SERVICES_CATEGORY = "1.02"
PURCHASES_CATEGORY = "2.01"
CARD_FEES_CATEGORY = "2.11"

CREDIT, DEBIT = "credit", "debit"
ZERO = Decimal("0.00")
CENT = Decimal("0.01")


def cents(value) -> Decimal:
    return Decimal(amount(value)).quantize(CENT, rounding=ROUND_HALF_UP)


def amount(value) -> Decimal:
    """The amount of a money field (django-money) or a decimal; zero for None"""
    if value is None:
        return Decimal(0)
    return getattr(value, "amount", value)


def brl(value) -> Money:
    return Money(cents(value), "BRL")


@dataclass
class Due:
    due_date: date
    amount: Decimal


@dataclass
class Settlement:
    """A settlement of an installment: amount is the principal (None = what is left)"""

    account: UUID | None
    payment_method: UUID | None = None
    cash_session: UUID | None = None
    paid_at: date | None = None
    amount: Decimal | None = None
    interest: Decimal | None = None
    fine: Decimal | None = None
    discount: Decimal | None = None


def new_transaction(account, direction: str, value, kind: str, description: str, **fields) -> FinancialTransaction:
    """A new entry of the account; post fills the balance and the stamps"""
    return FinancialTransaction(
        account_id=account, direction=direction, amount=brl(value), kind=kind, description=description, **fields
    )


def signed(t: FinancialTransaction) -> Decimal:
    return amount(t.amount) if t.direction == CREDIT else -amount(t.amount)


def optional_money(value):
    return scaled(amount(value), 2) if value is not None else None


def ident(value):
    return str(value) if value is not None else None


def transaction_json(t: FinancialTransaction) -> dict:
    return {
        "id": str(t.id),
        "createdAt": instant(t.created_at),
        "createdBy": ident(t.created_by),
        "accountId": str(t.account_id),
        "direction": t.direction,
        "amount": scaled(amount(t.amount), 2),
        "transactionDate": t.transaction_date.isoformat(),
        "description": t.description,
        "categoryId": ident(t.category_id),
        "costCenterId": ident(t.cost_center_id),
        "partnerId": ident(t.partner_id),
        "installmentId": ident(t.installment_id),
        "principalAmount": optional_money(t.principal_amount),
        "interestAmount": optional_money(t.interest_amount),
        "fineAmount": optional_money(t.fine_amount),
        "discountAmount": optional_money(t.discount_amount),
        "transferId": ident(t.transfer_id),
        "cashSessionId": ident(t.cash_session_id),
        "kind": t.kind,
        "reversalOf": ident(t.reversal_of_id),
        "reversedAt": instant(t.reversed_at) if t.reversed_at else None,
        "reconciled": t.reconciled,
        "balanceAfter": scaled(amount(t.balance_after), 2),
    }


def require_account(tx, id_, field: str) -> None:
    """422 on field unless the account exists and is active"""
    active = (
        FinancialAccount.objects.of(tx.tenant).filter(id=id_).values_list("active", flat=True).first()
        if id_ is not None
        else None
    )
    if active is None:
        raise problems.invalid(field, "Conta financeira não encontrada.")
    if not active:
        raise problems.invalid(field, "A conta financeira está inativa.")


def require_category(tx, id_, kind: str, field: str) -> None:
    """422 on field unless the category exists and, when kind is given, is of it"""
    found = (
        FinancialCategory.objects.of(tx.tenant).filter(id=id_).values_list("kind", flat=True).first()
        if id_ is not None
        else None
    )
    if found is None:
        raise problems.invalid(field, "Categoria financeira não encontrada.")
    if kind and found != kind:
        raise problems.invalid(
            field, "Informe uma categoria de receita." if kind == "income" else "Informe uma categoria de despesa."
        )


def category_by_code(tx, code: str):
    """A category of the seed by its code; None when the company removed or recoded it"""
    rows = FinancialCategory.objects.of(tx.tenant).filter(code=code).order_by("id")
    return rows.values_list("id", flat=True).first()


def post(tx, t: FinancialTransaction) -> FinancialTransaction:
    """Posts the transaction on its account: locks the account, moves its current balance and
    records the balance after. The caller fills the rest."""
    if amount(t.amount) <= 0:
        raise problems.invalid("amount", "O valor deve ser maior que zero.")
    rows = FinancialAccount.objects.of(tx.tenant).filter(id=t.account_id)
    balance = rows.select_for_update().values_list("current_balance", flat=True).first()
    if balance is None:
        raise problems.invalid("accountId", "Conta financeira não encontrada.")
    t.amount = brl(t.amount)
    after = cents(amount(balance) + signed(t))
    rows.update(current_balance=brl(after))
    t.balance_after = brl(after)
    t.id = new_id()
    t.tenant_id = tx.tenant
    t.created_at = tx.now
    t.created_by = tx.actor
    if t.transaction_date is None:
        t.transaction_date = sao_paulo_today()
    t.save(force_insert=True)
    return t


def lock_transaction(tx, id_) -> FinancialTransaction | None:
    """The transaction, locked until the commit; None when there is none"""
    return FinancialTransaction.objects.of(tx.tenant).filter(id=id_).select_for_update().first()


def reverse(tx, original: FinancialTransaction, description: str = "") -> FinancialTransaction:
    """Posts the opposite transaction (kind reversal), once; a settlement reopens its installment"""
    if original.kind == "reversal":
        raise problems.conflict("not_reversible", "Um estorno não é estornado.")
    if original.reversed_at is not None:
        raise problems.conflict("already_reversed", "Este lançamento já foi estornado.")
    direction = DEBIT if original.direction == CREDIT else CREDIT
    reversal = new_transaction(
        original.account_id,
        direction,
        original.amount,
        "reversal",
        description or "Estorno: " + original.description,
        category_id=original.category_id,
        cost_center_id=original.cost_center_id,
        partner_id=original.partner_id,
        installment_id=original.installment_id,
        transfer_id=original.transfer_id,
        cash_session_id=original.cash_session_id,
        reversal_of_id=original.id,
    )
    reversal = post(tx, reversal)
    FinancialTransaction.objects.of(tx.tenant).filter(id=original.id).update(reversed_at=tx.now)
    original.reversed_at = tx.now
    if original.installment_id is not None and original.kind == "settlement":
        existing, title, at = find_title_of(tx, original.installment_id)
        if existing is None:
            raise problems.not_found()
        row = title.children["installments"][at]

        def less(name: str, by) -> Decimal:
            value = cents(row.get(name))
            return cents(value - amount(by)) if by is not None else value

        paid = less("paidAmount", original.principal_amount)
        row["interestAmount"] = less("interestAmount", original.interest_amount)
        row["fineAmount"] = less("fineAmount", original.fine_amount)
        row["discountAmount"] = less("discountAmount", original.discount_amount)
        row["paidAmount"] = paid
        if row.get("status") != "cancelled":
            row["status"] = "open" if paid == 0 else "partial"
        if paid == 0:
            row["paidAt"] = None
        refresh(title)
        resources.write(tx, existing, title)
    return reversal


def title_spec():
    from finance.titles import TITLE

    return TITLE


def find_title_of(tx, installment):
    """The title of the installment, locked: as stored, a copy to change and the index of the
    installment; (None, None, 0) when the company has no such installment"""
    title = FinancialInstallment.objects.of(tx.tenant).filter(id=installment).values_list("title_id", flat=True).first()
    if title is None:
        return None, None, 0
    existing = resources.find(title_spec(), tx.tenant, title, lock=True)
    if existing is None:
        return None, None, 0
    rows = existing.children["installments"]
    at = next((i for i, row in enumerate(rows) if row.get("id") == installment), 0)
    return existing, existing.clone(), at


def settle(tx, title, at: int, s: Settlement, field: str = "") -> FinancialTransaction:
    """Settles (part of) the installment at of the title: the principal, plus interest and fine,
    less the discount, enters (receivable) or leaves (payable) the account in one transaction.

    For an installment of 100.00 settled with amount 60.00, interest 2.00 and discount 1.00, 61.00
    moves in the account, the installment has paidAmount 60.00 and is partial, and 40.00 is left.
    Only the principal counts toward what is owed. The caller writes the title after."""
    code = title.get("code")
    row = title.children["installments"][at]
    if title.get("status") == "cancelled" or row.get("status") == "cancelled":
        raise problems.conflict("invalid_status", f"O título {code} está cancelado.")
    if row.get("status") == "paid":
        raise problems.conflict("invalid_status", "A parcela já está paga.")
    require_account(tx, s.account, field + "accountId")
    remaining = cents(row.get("amount")) - cents(row.get("paidAmount"))
    principal = remaining if s.amount is None else s.amount
    interest, fine, discount = (v if v is not None else Decimal(0) for v in (s.interest, s.fine, s.discount))
    if principal <= 0 or principal > remaining:
        raise problems.invalid(field + "amount", f"O valor deve ser maior que zero e até {plain(remaining)}.")
    paid = principal + interest + fine - discount
    if paid <= 0:
        raise problems.invalid(field + "discount", "O desconto deve ser menor que o valor da baixa.")
    today = sao_paulo_today()
    paid_at = s.paid_at or today
    if paid_at > today:
        raise problems.invalid(field + "paidAt", "A data da baixa não pode ser futura.")
    direction = CREDIT if title.get("kind") == "receivable" else DEBIT
    description = f"{title.get('description')} ({row.get('installmentNumber')}/{row.get('installmentsCount')})"
    t = new_transaction(
        s.account,
        direction,
        paid,
        "settlement",
        description,
        transaction_date=paid_at,
        category_id=title.get("categoryId"),
        cost_center_id=title.get("costCenterId"),
        partner_id=title.get("partnerId"),
        installment_id=row.get("id"),
        principal_amount=brl(principal),
        interest_amount=brl(interest),
        fine_amount=brl(fine),
        discount_amount=brl(discount),
        cash_session_id=s.cash_session,
    )
    t = post(tx, t)

    def more(name: str, by) -> Decimal:
        return cents(cents(row.get(name)) + by)

    paid_amount = more("paidAmount", principal)
    row["interestAmount"] = more("interestAmount", interest)
    row["fineAmount"] = more("fineAmount", fine)
    row["discountAmount"] = more("discountAmount", discount)
    row["paidAmount"] = paid_amount
    row["status"] = "paid" if paid_amount >= cents(row.get("amount")) else "partial"
    row["paidAt"] = paid_at
    if s.payment_method is not None:
        row["paymentMethodId"] = s.payment_method
    refresh(title)
    return t


def plain(value: Decimal) -> str:
    """The number as Go's decimal.String prints it: 60, 60.5"""
    text = format(Decimal(value).normalize(), "f")
    return text


def refresh(title) -> None:
    """The status of the title follows its installments"""
    rows = title.children["installments"]
    paid = sum((cents(r.get("paidAmount")) for r in rows), ZERO)
    title.set("paidAmount", cents(paid))
    if title.get("status") == "cancelled":
        return
    if rows and all(r.get("status") == "paid" for r in rows):
        title.set("status", "paid")
    elif any(cents(r.get("paidAmount")) > 0 for r in rows):
        title.set("status", "partial")
    else:
        title.set("status", "open")


def number_installments(title) -> None:
    """The installments get their number and count, in their order"""
    rows = title.children["installments"]
    for i, row in enumerate(rows):
        row["installmentNumber"] = i + 1
        row["installmentsCount"] = len(rows)


def installment(due: Due, payment_method=None, with_id: bool = True) -> dict:
    """A new installment, open, of the due"""
    row = title_spec().children[0].row()
    row["id"] = new_id() if with_id else None
    row["dueDate"] = due.due_date
    row["amount"] = cents(due.amount)
    row["paymentMethodId"] = payment_method
    return row


@dataclass
class NewTitle:
    """What a document (a sale, a purchase receipt) says of its title"""

    kind: str
    partner: UUID | None
    description: str
    category: UUID | None
    store: UUID | None
    source_type: str
    source_id: UUID
    dues: list[Due]
    payment_method: UUID | None = None
    document_number: str | None = None


def create_title(tx, n: NewTitle):
    """Creates the title of a document with its installments (number from the sequence), in the
    order of the dues"""
    title = title_spec().empty()
    title.id = new_id()
    today = sao_paulo_today()
    title.values.update(
        {
            "kind": n.kind,
            "partnerId": n.partner,
            "description": n.description,
            "categoryId": n.category,
            "storeId": n.store,
            "sourceType": n.source_type,
            "sourceId": n.source_id,
            "totalAmount": cents(sum((d.amount for d in n.dues), Decimal(0))),
            "issueDate": today,
            "competenceDate": today,
            "documentNumber": n.document_number,
        }
    )
    documents.number(tx, title, "financial_title")
    title.children["installments"] = [installment(d, n.payment_method) for d in n.dues]
    number_installments(title)
    resources.insert(tx, title)
    return title


def cancel(title, reason: str | None, now) -> None:
    """Cancels the title, only without settlements (reverse them first)"""
    if title.get("status") == "cancelled":
        return
    if any(cents(r.get("paidAmount")) > 0 for r in title.children["installments"]):
        raise problems.conflict(
            "title_has_settlements", f"O título {title.get('code')} tem baixas: estorne-as antes de cancelar."
        )
    title.set("status", "cancelled")
    title.set("cancelledAt", now)
    title.set("cancelReason", reason)
    for row in title.children["installments"]:
        row["status"] = "cancelled"


def _first_takes_the_cents(dues: list[Due], left: Decimal) -> list[Due]:
    if left and dues:
        dues[0].amount = cents(dues[0].amount + left)
    if any(d.amount <= 0 for d in dues):
        raise problems.invalid("installments", "O valor é pequeno demais para tantas parcelas.")
    return dues


def split(total: Decimal, terms, start: date) -> list[Due]:
    """Splits the total by the installments of a term ([{days, percent}], docs/04 §11.6): each is
    its percent of the total, due its days after start; the cents left go to the first"""
    dues = []
    given = Decimal(0)
    for item in terms if isinstance(terms, list) else []:
        item = item if isinstance(item, dict) else {}
        days = item.get("days")
        days = int(days) if isinstance(days, int | Decimal) and int(days) == days and days >= 0 else 0
        try:
            percent = Decimal(str(item.get("percent")))
        except ArithmeticError:
            percent = Decimal(0)
        # Down, so what is left is never negative
        value = (total * percent / 100).quantize(CENT, rounding=ROUND_DOWN)
        dues.append(Due(start + timedelta(days=days), value))
        given += value
    return _first_takes_the_cents(dues, total - given)


def term_installments(tx, term):
    """The installments of the payment term; (None, False) when there is none"""
    from registers.models import PaymentTerm

    row = PaymentTerm.objects.of(tx.tenant).filter(id=term).values_list("installments", flat=True)
    found = list(row[:1])
    if not found:
        return None, False
    return found[0], True


def add_months(day: date, n: int) -> date:
    """day plus n months, on the last day of a shorter month"""
    month = day.month - 1 + n
    year, month = day.year + month // 12, month % 12 + 1
    return date(year, month, min(day.day, calendar.monthrange(year, month)[1]))


def split_monthly(total: Decimal, count: int, first: date) -> list[Due]:
    """count equal monthly installments from first; the cents left go to the first: 100.00 in 3
    is 33.34, 33.33, 33.33"""
    each = (total / count).quantize(CENT, rounding=ROUND_DOWN)
    dues = [Due(add_months(first, i), each) for i in range(count)]
    return _first_takes_the_cents(dues, total - each * count)


def has_transactions(tenant: str, account) -> bool:
    return FinancialTransaction.objects.of(tenant).filter(account_id=account).exists()
