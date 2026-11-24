"""
Cash sessions (docs/04 §8, §11.6), as the Go API's sales/cash.go: an operator opens one per store
in a cash account; the cash sales, withdrawals and supplies move it; closing compares the amount
counted with the expected one and posts the difference. Without cash_sessions.read_all an
operator only sees their own sessions. A sale made offline while a session was open joins it even
when it arrives after the closing (late, docs/13 §3.3).
"""

from decimal import Decimal

from django.db.models import Sum
from django.urls import path

from core import access, problems, resources
from core.audit import Tx
from core.http import body_of, created, ok, origin_of, page_response, paging, required, text_param, uuid_param
from core.ids import path_id
from core.json import instant, scaled
from core.resources import View
from core.spec import NOT_NULL, Dec, Errors, F, Kind, Spec, check, decimal_min, digits, max_len, typed
from finance import service as finance
from finance.models import CashSession, FinancialAccount, FinancialTransaction
from finance.service import CREDIT, DEBIT, amount, cents, transaction_json
from registers.models import Store
from sales.models import SalesOrderPayment

READ_ALL = "cash_sessions.read_all"

# Kept by the endpoints below, never by a body
CASH_SESSION = Spec(
    entity="CashSession",
    model=CashSession,
    permission="cash_sessions",
    fields=[
        F("storeId", Kind.UUID, attr="store_id"),
        # The cash account the money is in
        F("financialAccountId", Kind.UUID, attr="financial_account_id"),
        F("operatorId", Kind.UUID, attr="operator_id"),
        # open or closed
        F("status").value("open").of("open", "closed"),
        F("openedAt", Kind.INSTANT),
        Dec("openingAmount", 2).value("0.00"),
        F("closedAt", Kind.INSTANT),
        Dec("closingAmountDeclared", 2),
        Dec("closingAmountExpected", 2),
        # declared - expected
        Dec("difference", 2),
        # Totals of the sales by payment method
        F("closingSummary", Kind.JSON),
        F("notes"),
        # The cash of the sales made offline that arrived after the closing (late)
        Dec("lateCash", 2).value("0.00"),
    ],
)


def sessions(tenant: str, store=None, status: str = "", operator=None):
    query = CashSession.objects.of(tenant)
    if store is not None:
        query = query.filter(store_id=store)
    if status:
        query = query.filter(status=status)
    if operator is not None:
        query = query.filter(operator_id=operator)
    return query


def records(query) -> list:
    return [resources.from_instance(CASH_SESSION, row) for row in query]


class Sessions(View):
    def get(self, request):
        """The sessions, newest first"""
        caller = access.authenticate(request)
        tenant = caller.company()
        o = origin_of(request)
        page, size = paging(o)
        store = uuid_param(o, "storeId")
        operator = uuid_param(o, "operatorId") if caller.can(READ_ALL) else caller.user_id
        query = sessions(tenant, store, text_param(o, "status"), operator)
        total = query.count()
        rows = query.order_by("-opened_at", "-id")[page * size : page * size + size]
        return page_response(o, resources.present_all(caller, records(rows)), page, size, total)


class Current(View):
    """The open session of the user in the store"""

    def get(self, request):
        caller = access.authenticate(request)
        tenant = caller.company()
        store = uuid_param(origin_of(request), "storeId")
        if store is None:
            raise problems.invalid("storeId", "Informe a loja.")
        found = records(sessions(tenant, store, "open", caller.user_id)[:1])
        if not found:
            raise problems.not_found()
        return ok(resources.present(caller, found[0]))


def session_of(caller, id_):
    """The session; 404 when it is another operator's and the caller cannot see them all"""
    found = resources.find(CASH_SESSION, caller.company(), id_)
    if found is None:
        raise problems.not_found()
    if found.get("operatorId") != caller.user_id and not caller.can(READ_ALL):
        raise problems.not_found()
    return found


def answer(caller, id_):
    return resources.present(caller, session_of(caller, id_))


class Session(View):
    def get(self, request, id):
        caller = access.authenticate(request)
        return ok(answer(caller, path_id(id)))


class Open(View):
    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request), "open")
        store = typed(body, "storeId", Kind.UUID)
        account = typed(body, "financialAccountId", Kind.UUID)
        opening = typed(body, "openingAmount", Kind.DECIMAL)
        # The opening amount comes from this account (a transfer into the cash)
        source = typed(body, "fromAccountId", Kind.UUID)
        errs = Errors()
        if store is None:
            errs.add("storeId", "não deve ser nulo")
        if account is None:
            errs.add("financialAccountId", "não deve ser nulo")
        check(errs, "openingAmount", opening, [decimal_min("0"), digits(13, 2)])
        errs.check()
        tenant = caller.allow("cash_sessions.open")
        with Tx(tenant, caller.user_id) as tx:
            if not Store.objects.of(tenant).filter(id=store).exists():
                raise problems.invalid("storeId", "Loja não encontrada.")
            finance.require_account(tx, account, "financialAccountId")
            if FinancialAccount.objects.of(tenant).get(id=account).kind != "cash":
                raise problems.invalid("financialAccountId", "Informe uma conta do tipo caixa.")
            if sessions(tenant, store, "open", caller.user_id).exists():
                raise problems.conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.")
            opening = cents(opening or 0)
            session = CASH_SESSION.empty()
            session.values.update(
                {
                    "storeId": store,
                    "financialAccountId": account,
                    "operatorId": caller.user_id,
                    "openedAt": tx.now,
                    "openingAmount": opening,
                }
            )
            resources.insert(tx, session)
            if source is not None and opening > 0:
                finance.require_account(tx, source, "fromAccountId")
                if source == account:
                    raise problems.invalid("fromAccountId", "A origem deve ser outra conta.")
                for side, direction in ((source, DEBIT), (account, CREDIT)):
                    t = finance.new_transaction(
                        side, direction, opening, "cash_opening", "Abertura de caixa", cash_session_id=session.id
                    )
                    finance.post(tx, t)
        return created(answer(caller, session.id), origin_of(request).base + "/v1/cash-sessions/" + str(session.id))


def lock_own_open(caller, tx, id_):
    """The user's own open session, locked (the operator closes their cash; read_all may close
    any)"""
    session = resources.find(CASH_SESSION, tx.tenant, id_, lock=True)
    if session is None:
        raise problems.not_found()
    if session.get("operatorId") != caller.user_id and not caller.can(READ_ALL):
        raise problems.not_found()
    if session.get("status") != "open":
        raise problems.conflict("invalid_status", "O caixa já está fechado.")
    return session


def move(direction: str, kind: str, label: str):
    """A withdrawal (sangria) or a supply (suprimento) of the cash"""

    class Move(View):
        def post(self, request, id):
            caller = access.authenticate(request)
            id_ = path_id(id)
            body = required(body_of(request), "move")
            value = typed(body, "amount", Kind.DECIMAL)
            description = typed(body, "description", Kind.TEXT)
            errs = Errors()
            check(errs, "amount", value, [NOT_NULL, decimal_min("0", False), digits(13, 2)])
            check(errs, "description", description, [max_len(255)])
            errs.check()
            tenant = caller.allow("cash_sessions.open")
            with Tx(tenant, caller.user_id) as tx:
                session = lock_own_open(caller, tx, id_)
                text = (description or "").strip()
                t = finance.new_transaction(
                    session.get("financialAccountId"),
                    direction,
                    value,
                    kind,
                    f"{label}: {text}" if text else label,
                    cash_session_id=session.id,
                )
                posted = finance.post(tx, t)
            return ok(transaction_json(FinancialTransaction.objects.of(tenant).get(id=posted.id)))

    return Move.as_view()


def summary_of(tenant: str, session) -> tuple[dict, Decimal, list]:
    """expected = opening + cash sales + supplies − withdrawals (docs/04 §11.6): the cash sales are
    posted net of the change, and their reversals count against them"""
    rows = FinancialTransaction.objects.of(tenant).filter(
        cash_session_id=session.id, account_id=session.get("financialAccountId")
    )
    sales = supplies = withdrawals = Decimal(0)
    for kind, direction, value in rows.exclude(kind="cash_opening").values_list("kind", "direction", "amount"):
        value = amount(value)
        if kind == "cash_supply":
            supplies += value
        elif kind == "cash_withdrawal":
            withdrawals += value
        elif kind in ("settlement", "reversal"):
            sales += value if direction == CREDIT else -value
    totals = (
        SalesOrderPayment.objects.of(tenant)
        .filter(sales_order__cash_session_id=session.id, sales_order__status="completed")
        .values("payment_method_id", "payment_method__name", "payment_method__kind", "payment_method__sort_order")
        .annotate(total=Sum("amount"))
        .order_by("payment_method__sort_order", "payment_method__name")
    )
    methods = [
        {
            "paymentMethodId": str(t["payment_method_id"]),
            "name": t["payment_method__name"],
            "kind": t["payment_method__kind"],
            "amount": scaled(cents(t["total"]), 2),
        }
        for t in totals
    ]
    opening = cents(session.get("openingAmount"))
    expected = cents(opening + sales + supplies - withdrawals)
    view = {
        "id": str(session.id),
        "status": session.get("status"),
        "openingAmount": scaled(opening, 2),
        "cashSales": scaled(cents(sales), 2),
        "supplies": scaled(cents(supplies), 2),
        "withdrawals": scaled(cents(withdrawals), 2),
        "expected": scaled(expected, 2),
        "methods": methods,
    }
    return view, expected, methods


def late(tx, id_) -> None:
    """Joins a document made offline to a session closed before it arrived (docs/13 §3.3): the
    money was in the cash when it was counted, so the expected amount grows by its cash and the
    difference of the closing shrinks by it (a surplus is explained, or a shortage shows). The
    adjustment of the closing is corrected by the same amount, so the account keeps the amount
    counted. Called after the document's money was collected, with the session locked."""
    stored = resources.find(CASH_SESSION, tx.tenant, id_, lock=True)
    if stored is None:
        raise RuntimeError(f"no cash session {id_}")
    # The totals by method of the closing stay as they were (the sale is not written yet); the
    # summary of the session (GET .../summary) has it
    _, expected, _ = summary_of(tx.tenant, stored)
    before = cents(stored.get("closingAmountExpected") or 0)
    declared = cents(stored.get("closingAmountDeclared") or 0)
    delta = cents(expected - before)
    if not delta:
        return
    session = stored.clone()
    # More cash expected: the surplus posted at the closing was this money, taken back
    t = finance.new_transaction(
        session.get("financialAccountId"),
        DEBIT if delta > 0 else CREDIT,
        abs(delta),
        "cash_closing_adjustment",
        "Venda offline depois do fechamento",
        cash_session_id=session.id,
    )
    finance.post(tx, t)
    session.set("closingAmountExpected", expected)
    session.set("difference", cents(declared - expected))
    session.set("lateCash", cents(cents(stored.get("lateCash") or 0) + delta))
    resources.write(tx, stored, session)


def pending_devices(tenant: str, session) -> list[dict]:
    """The devices of the operator with sales still in their queue (docs/13 §3.3), for the closing
    to warn about them; it does not stop the closing (a phone may be lost)"""
    from core.models import SyncDevice

    rows = SyncDevice.objects.of(tenant).filter(
        user_id=session.get("operatorId"), pending__gt=0, revoked_at__isnull=True
    )
    return [
        {
            "id": str(d.id),
            "number": d.number,
            "name": d.name,
            "platform": d.platform,
            "pending": d.pending,
            "lastSeenAt": instant(d.last_seen_at),
        }
        for d in rows.order_by("number")
    ]


class Summary(View):
    """The totals by payment method and the cash expected, and the devices of the operator with
    sales still to send (pendingDevices: the closing warns, it does not stop)"""

    openapi_response = "CashSummary"

    def get(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        caller.require("cash_sessions.open")
        session = session_of(caller, id_)
        summary = summary_of(caller.company(), session)[0]
        summary["pendingDevices"] = pending_devices(caller.company(), session)
        return ok(summary)


class Close(View):
    def post(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        body = required(body_of(request), "close")
        declared = typed(body, "closingAmountDeclared", Kind.DECIMAL)
        notes = typed(body, "notes", Kind.TEXT)
        errs = Errors()
        check(errs, "closingAmountDeclared", declared, [NOT_NULL, decimal_min("0"), digits(13, 2)])
        check(errs, "notes", notes, [max_len(5000)])
        errs.check()
        tenant = caller.allow("cash_sessions.close")
        with Tx(tenant, caller.user_id) as tx:
            stored = lock_own_open(caller, tx, id_)
            _, expected, methods = summary_of(tenant, stored)
            declared = cents(declared)
            difference = cents(declared - expected)
            session = stored.clone()
            session.values.update(
                {
                    "closingAmountExpected": expected,
                    "closingAmountDeclared": declared,
                    "difference": difference,
                    "closingSummary": methods,
                    "notes": notes,
                }
            )
            if difference:
                direction, label = (CREDIT, "Sobra de caixa") if difference > 0 else (DEBIT, "Falta de caixa")
                t = finance.new_transaction(
                    session.get("financialAccountId"),
                    direction,
                    abs(difference),
                    "cash_closing_adjustment",
                    label,
                    cash_session_id=session.id,
                )
                finance.post(tx, t)
            session.set("status", "closed")
            session.set("closedAt", tx.now)
            resources.write(tx, stored, session)
        return ok(answer(caller, id_))


urlpatterns = [
    path("v1/cash-sessions", Sessions.as_view()),
    path("v1/cash-sessions/current", Current.as_view()),
    path("v1/cash-sessions/open", Open.as_view()),
    path("v1/cash-sessions/<str:id>", Session.as_view()),
    path("v1/cash-sessions/<str:id>/withdrawal", move(DEBIT, "cash_withdrawal", "Sangria")),
    path("v1/cash-sessions/<str:id>/supply", move(CREDIT, "cash_supply", "Suprimento")),
    path("v1/cash-sessions/<str:id>/summary", Summary.as_view()),
    path("v1/cash-sessions/<str:id>/close", Close.as_view()),
]
