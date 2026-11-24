"""
The money of a sale or a service order (docs/04 §11.3), as the Go API's sales/charges.go: the
payments must add up to the total (cash may give change); cash needs the operator's open cash
session in the store. Each payment becomes a receivable of the document: open (store credit,
bank slip) or settled at once in the account of its method (cash in the session's), less the fee.
A document made offline joins the session that was open when it was made, even one closed since
(session_at, docs/13 §3.3).
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import date, datetime, timedelta
from decimal import Decimal
from uuid import UUID

from django.db.models import Q

from core import problems, resources
from core.text import sao_paulo_today
from finance import service as finance
from finance.models import CashSession, FinancialTransaction
from finance.service import Due, cents
from registers.models import PaymentMethod

# Until the company settings exist (docs/02 §11)
REQUIRE_CASH_SESSION = True


@dataclass
class Charge:
    """What is charged: the document (sourceType, sourceId, label as "Venda PV-000001")"""

    source_type: str
    source_id: UUID
    label: str
    customer: UUID | None
    store: UUID
    issue_date: date
    payment_term: UUID | None
    total: Decimal
    category_code: str
    # When the document was made without connection (a sale of the desktop or the mobile): it
    # joins the session open at that time, even one closed since (docs/13 §3.3)
    offline_at: datetime | None = None


@dataclass
class Payment:
    method: UUID | None
    amount: Decimal
    installments: int = 1
    received: Decimal | None = None
    first_due_date: date | None = None


@dataclass
class Checked:
    """The checked payments: their methods, the change and the cash session they join"""

    methods: list[PaymentMethod] = field(default_factory=list)
    change: Decimal = Decimal("0.00")
    session: CashSession | None = None


def payments_of(rows: list[dict]) -> list[Payment]:
    """The payments of the payments child of a record"""
    return [
        Payment(
            row.get("paymentMethodId"),
            row.get("amount") or Decimal(0),
            row.get("installments") or 1,
            row.get("receivedAmount"),
            row.get("firstDueDate"),
        )
        for row in rows
    ]


def find_method(tx, id_) -> PaymentMethod | None:
    return PaymentMethod.objects.of(tx.tenant).filter(id=id_).first() if id_ is not None else None


def check_payments(tx, charge: Charge, payments: list[Payment]) -> Checked:
    checked = Checked()
    paid, change = Decimal(0), Decimal(0)
    for i, payment in enumerate(payments):
        prefix = f"payments[{i}]."
        method = find_method(tx, payment.method)
        if method is None or not method.active:
            raise problems.invalid(prefix + "paymentMethodId", "Forma de pagamento não encontrada ou inativa.")
        if payment.installments > method.max_installments:
            raise problems.invalid(
                prefix + "installments", f"{method.name} aceita até {method.max_installments} parcelas."
            )
        if method.generates_receivable and charge.customer is None:
            raise problems.invalid("customerId", method.name + " exige o cliente.")
        if payment.received is not None:
            if not method.allows_change:
                raise problems.invalid(prefix + "receivedAmount", method.name + " não dá troco.")
            if payment.received < payment.amount:
                raise problems.invalid(prefix + "receivedAmount", "O valor recebido é menor que o pagamento.")
            change += payment.received - payment.amount
        paid += payment.amount
        checked.methods.append(method)
    if paid != charge.total:
        raise problems.invalid(
            "payments",
            f"A soma dos pagamentos ({finance.plain(paid)}) deve ser igual ao total ({finance.plain(charge.total)}).",
        )
    # The document joins the operator's open session (made offline, the one open then); its cash
    # goes to the session's account
    cash = any(m.kind == "cash" for m in checked.methods)
    if charge.offline_at is not None:
        checked.session = session_at(tx, charge.store, charge.offline_at)
    if checked.session is None:
        checked.session = (
            open_session(tx, charge.store) if cash and REQUIRE_CASH_SESSION else find_session(tx, charge.store)
        )
    checked.change = cents(change)
    return checked


def find_session(tx, store) -> CashSession | None:
    """The open cash session of the user in the store, locked so it is not closed while a
    document takes its money"""
    rows = CashSession.objects.of(tx.tenant).filter(operator_id=tx.actor, store_id=store, status="open")
    return rows.select_for_update(no_key=True).first()


def session_at(tx, store, at: datetime) -> CashSession | None:
    """The session of the user in the store that was open at the time (None: none), the newest.
    Locked for update, not as in find_session: a closed one is changed when a document joins it
    late (sales.cash.late), and two of them sharing it would deadlock."""
    rows = CashSession.objects.of(tx.tenant).filter(operator_id=tx.actor, store_id=store, opened_at__lte=at)
    rows = rows.filter(Q(closed_at__isnull=True) | Q(closed_at__gte=at))
    return rows.order_by("-opened_at").select_for_update().first()


def open_session(tx, store) -> CashSession:
    """The open cash session of the user in the store (409 cash_session_required)"""
    session = find_session(tx, store)
    if session is None:
        raise problems.conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.")
    return session


def category(tx, charge: Charge, field_name: str):
    found = finance.category_by_code(tx, charge.category_code)
    if found is None:
        raise problems.invalid(field_name, f"O plano de contas não tem a categoria {charge.category_code}.")
    return found


def title(charge: Charge, description: str, category_id, dues: list[Due], method=None) -> finance.NewTitle:
    return finance.NewTitle(
        "receivable",
        charge.customer,
        description,
        category_id,
        charge.store,
        charge.source_type,
        charge.source_id,
        dues,
        method,
    )


def collect(tx, charge: Charge, payments: list[Payment], checked: Checked) -> None:
    for i, payment in enumerate(payments):
        collect_one(tx, charge, payment, checked.methods[i], checked.session, f"payments[{i}].")


def receivable(tx, charge: Charge, installments) -> None:
    """Without payments, one receivable of the total by the term from the issue date"""
    if charge.customer is None:
        raise problems.invalid("customerId", "A conta a receber exige o cliente.")
    category_id = category(tx, charge, "paymentTermId")
    dues = finance.split(charge.total, installments, charge.issue_date)
    finance.create_title(tx, title(charge, charge.label, category_id, dues))


def collect_one(tx, charge: Charge, payment: Payment, method: PaymentMethod, session, prefix: str) -> None:
    category_id = category(tx, charge, prefix + "paymentMethodId")
    description = f"{charge.label} ({method.name})"
    today = sao_paulo_today()
    value = payment.amount
    if method.generates_receivable:
        first = payment.first_due_date or today + timedelta(days=30)
        terms, found = None, False
        if charge.payment_term is not None and payment.installments == 1:
            terms, found = finance.term_installments(tx, charge.payment_term)
        if found:
            dues = finance.split(value, terms, charge.issue_date)
        else:
            dues = finance.split_monthly(value, max(payment.installments, 1), first)
        finance.create_title(tx, title(charge, description, category_id, dues, method.id))
        return
    in_session = session if method.kind == "cash" else None
    if in_session is not None:
        account = in_session.financial_account_id
    elif method.financial_account_id is not None:
        account = method.financial_account_id
    else:
        raise problems.invalid(
            prefix + "paymentMethodId", f"{method.name} não tem conta financeira: informe-a na forma de pagamento."
        )
    due = Due(today + timedelta(days=max(method.days_to_settle, 0)), value)
    stored = finance.create_title(tx, title(charge, description, category_id, [due], method.id))
    changed = stored.clone()
    s = finance.Settlement(account, method.id, in_session.id if in_session else None, today)
    finance.settle(tx, changed, 0, s, prefix)
    fee_percent = method.fee_percent or Decimal(0)
    if fee_percent > 0:
        fee = cents(value * fee_percent / 100)
        if fee > 0:
            row = changed.children["installments"][0]
            t = finance.new_transaction(
                account,
                finance.DEBIT,
                fee,
                "fee",
                f"Taxa {method.name} — {charge.label}",
                category_id=finance.category_by_code(tx, finance.CARD_FEES_CATEGORY),
                installment_id=row["id"],
            )
            finance.post(tx, t)
            row["feeAmount"] = fee
    resources.write(tx, stored, changed)


def undo(tx, source_type: str, source_id, reason: str) -> None:
    """Undoes the money of the document: the settlements and fees made at once are reversed and
    the titles cancelled. A receivable already (partly) paid stops it (409): reverse its
    settlements first."""
    from finance.models import FinancialTitle
    from finance.titles import TITLE

    ids = FinancialTitle.objects.of(tx.tenant).filter(source_type=source_type, source_id=source_id)
    for id_ in ids.order_by("number").values_list("id", flat=True):
        t = resources.find(TITLE, tx.tenant, id_)
        for row in t.children["installments"]:
            method = find_method(tx, row.get("paymentMethodId"))
            transactions = list(
                FinancialTransaction.objects.of(tx.tenant)
                .filter(installment_id=row["id"], reversed_at__isnull=True, kind__in=("settlement", "fee"))
                .order_by("id")
                .select_for_update()
            )
            if (method is None or method.generates_receivable) and transactions:
                raise problems.conflict(
                    "title_has_settlements",
                    f"O título {t.get('code')} já tem baixas: estorne-as antes de cancelar.",
                )
            for transaction in transactions:
                finance.reverse(tx, transaction, reason)
        # As the reversals left it
        stored = resources.find(TITLE, tx.tenant, id_, lock=True)
        if stored is not None:
            changed = stored.clone()
            finance.cancel(changed, reason, tx.now)
            resources.write(tx, stored, changed)
