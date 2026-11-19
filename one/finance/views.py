"""
The finance routes beyond the generic CRUD, as the Go API's finance/finance.go: the chart of
accounts as a tree, cancelling a title, the installments as an agenda, settlements (one or a
batch), the transactions (entries and reversals) and the statement of an account.
"""

from datetime import timedelta
from decimal import Decimal

from django.db.models import Case, F, Q, Sum, When
from django.urls import path

from core import access, documents, problems, resources
from core.audit import Tx
from core.http import (
    body_of,
    created,
    date_param,
    flag,
    ok,
    optional_object,
    origin_of,
    page_response,
    paging,
    required,
    text_param,
    uuid_param,
)
from core.ids import path_id
from core.json import scaled
from core.resources import View, routes
from core.spec import NOT_BLANK, NOT_NULL, Errors, Kind, check, decimal_min, digits, items_of, max_len, pattern, typed
from core.text import sao_paulo_today
from finance import models, service
from finance.service import CREDIT, DEBIT, Settlement, amount, cents, transaction_json
from finance.specs import ACCOUNT, CATEGORY, COST_CENTER
from finance.titles import MONEY, TITLE, TRANSFER, from_document, require
from registers.catalog import tree
from registers.models import Partner, PaymentMethod


class CategoryTree(View):
    """Every category, as a tree ordered by code and name"""

    def get(self, request):
        caller, tenant = access.start(request, CATEGORY.action("read"))
        rows = models.FinancialCategory.objects.of(tenant).order_by(F("code").asc(nulls_last=True), "name", "id")
        records = [resources.from_instance(CATEGORY, row) for row in rows]
        views = resources.present_all(caller, records)
        return ok(tree([(r.id, r.get("parentId"), v) for r, v in zip(records, views, strict=True)]))


class CancelTitle(View):
    """Cancels a manual title, only without settlements (reverse them first)"""

    def post(self, request, id):
        access.authenticate(request)
        body = required(body_of(request), "cancel")
        reason = typed(body, "reason", Kind.TEXT)
        errs = Errors()
        check(errs, "reason", reason, [NOT_BLANK, max_len(1000)])
        errs.check()

        def cancel(a: documents.Action) -> None:
            if a.status == "cancelled":
                raise documents.invalid_status(a.status, "cancelar")
            if a.record.get("sourceType") != "manual":
                raise from_document(a.record)
            service.cancel(a.record, reason.strip(), a.tx.now)

        return documents.run(request, id, TITLE, "financial_titles.cancel", cancel)


def installment_json(i: models.FinancialInstallment, today) -> dict:
    t = i.title
    paid = amount(i.paid_amount)
    open_ = i.status in ("open", "partial")
    return {
        "id": str(i.id),
        "titleId": str(t.id),
        "titleCode": t.code,
        "kind": t.kind,
        "description": t.description,
        "partnerId": str(t.partner_id) if t.partner_id else None,
        "partnerName": t.partner.name if t.partner_id else None,
        "categoryId": str(t.category_id),
        "installmentNumber": i.installment_number,
        "installmentsCount": i.installments_count,
        "dueDate": i.due_date.isoformat(),
        "amount": scaled(amount(i.amount), 2),
        "paidAmount": scaled(paid, 2),
        "remaining": scaled(amount(i.amount) - paid, 2),
        "status": i.status,
        "overdue": open_ and i.due_date < today,
        "paidAt": i.paid_at.isoformat() if i.paid_at else None,
        "paymentMethodId": str(i.payment_method_id) if i.payment_method_id else None,
        "sourceType": t.source_type,
        "sourceId": str(t.source_id) if t.source_id else None,
    }


def installments(tenant: str):
    return models.FinancialInstallment.objects.of(tenant).select_related("title", "title__partner")


def installment_view(tenant: str, id_) -> dict:
    found = installments(tenant).filter(id=id_).first()
    if found is None:
        raise problems.not_found()
    return installment_json(found, sao_paulo_today())


class Installments(View):
    """The installments by due date: the agenda of receivables and payables"""

    def get(self, request):
        _, tenant = access.start(request, "financial_titles.read")
        o = origin_of(request)
        page, size = paging(o)
        partner, category = uuid_param(o, "partnerId"), uuid_param(o, "categoryId")
        start, end = date_param(o, "dueFrom"), date_param(o, "dueTo")
        today = sao_paulo_today()
        query = installments(tenant)
        for attr, name in (("title__kind", "kind"), ("status", "status"), ("title__source_type", "sourceType")):
            if text_param(o, name):
                query = query.filter(**{attr: text_param(o, name)})
        if partner is not None:
            query = query.filter(title__partner_id=partner)
        if category is not None:
            query = query.filter(title__category_id=category)
        if start is not None:
            query = query.filter(due_date__gte=start)
        if end is not None:
            query = query.filter(due_date__lte=end)
        text = text_param(o, "q").strip()
        if text:
            query = query.filter(
                Q(title__code__unaccent__icontains=text)
                | Q(title__description__unaccent__icontains=text)
                | Q(title__partner__name__unaccent__icontains=text)
            )
        if flag(o, "overdue"):
            query = query.filter(due_date__lt=today, status__in=("open", "partial"))
        total = query.count()
        rows = query.order_by("due_date", "title__number", "installment_number")[page * size : page * size + size]
        return page_response(o, [installment_json(i, today) for i in rows], page, size, total)


class Installment(View):
    def get(self, request, id):
        _, tenant, id_ = access.start_with_id(request, "financial_titles.read", id)
        return ok(installment_view(tenant, id_))


def check_amounts(errs: Errors, prefix: str, values: dict) -> None:
    check(errs, prefix + "amount", values["amount"], [decimal_min("0", False), digits(13, 2)])
    for name in ("interest", "fine", "discount"):
        check(errs, prefix + name, values[name], [decimal_min("0"), digits(13, 2)])


def amounts_of(item: dict, prefix: str) -> dict:
    return {name: typed(item, name, Kind.DECIMAL, prefix + name) for name in ("amount", "interest", "fine", "discount")}


def settle_installment(tx, id_, s: Settlement, field: str = "") -> None:
    """Settles the installment in the transaction; field prefixes the errors of a batch item"""
    existing, title, at = service.find_title_of(tx, id_)
    if existing is None:
        if not field:
            raise problems.not_found()
        raise problems.invalid(field + "installmentId", "Parcela não encontrada.")
    require(tx, PaymentMethod, s.payment_method, field + "paymentMethodId", "Forma de pagamento não encontrada.")
    service.settle(tx, title, at, s, field)
    resources.write(tx, existing, title)


class Settle(View):
    def post(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        body = required(body_of(request), "settle")
        account = typed(body, "accountId", Kind.UUID)
        method = typed(body, "paymentMethodId", Kind.UUID)
        paid_at = typed(body, "paidAt", Kind.DATE)
        values = amounts_of(body, "")
        errs = Errors()
        if account is None:
            errs.add("accountId", "não deve ser nulo")
        check_amounts(errs, "", values)
        errs.check()
        tenant = caller.allow("financial_titles.settle")
        with Tx(tenant, caller.user_id) as tx:
            settle_installment(tx, id_, Settlement(account, method, None, paid_at, **values))
        return ok(installment_view(tenant, id_))


class SettleBatch(View):
    """Every item in the same account, method and date; all or none"""

    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request), "batch")
        account = typed(body, "accountId", Kind.UUID)
        method = typed(body, "paymentMethodId", Kind.UUID)
        paid_at = typed(body, "paidAt", Kind.DATE)
        raw = items_of(body)
        errs = Errors()
        if account is None:
            errs.add("accountId", "não deve ser nulo")
        if not raw:
            errs.add("items", "não deve estar vazio")
        elif len(raw) > 200:
            errs.add("items", "tamanho deve ser entre 0 e 200")
        items = []
        for i, item in enumerate(raw or []):
            p = f"items[{i}]"
            if item is None:
                errs.add(p, "não deve ser nulo")
                continue
            installment = typed(item, "installmentId", Kind.UUID, p + ".installmentId")
            if installment is None:
                errs.add(p + ".installmentId", "não deve ser nulo")
            values = amounts_of(item, p + ".")
            check_amounts(errs, p + ".", values)
            items.append((i, installment, values))
        errs.check()
        tenant = caller.allow("financial_titles.settle")
        with Tx(tenant, caller.user_id) as tx:
            # Locks in id order, as the stock does
            for i, installment, values in sorted(items, key=lambda item: item[1].bytes):
                s = Settlement(account, method, None, paid_at, **values)
                settle_installment(tx, installment, s, f"items[{i}].")
        return ok([installment_view(tenant, installment) for _, installment, _ in items])


def transaction_view(tenant: str, id_) -> dict:
    found = models.FinancialTransaction.objects.of(tenant).filter(id=id_).first()
    if found is None:
        raise problems.not_found()
    return transaction_json(found)


class Transactions(View):
    def get(self, request):
        """The entries, newest first"""
        _, tenant = access.start(request, "financial_transactions.read")
        o = origin_of(request)
        page, size = paging(o)
        query = models.FinancialTransaction.objects.of(tenant)
        for attr, name in (
            ("account_id", "accountId"),
            ("category_id", "categoryId"),
            ("cash_session_id", "cashSessionId"),
        ):
            value = uuid_param(o, name)
            if value is not None:
                query = query.filter(**{attr: value})
        start, end = date_param(o, "dateFrom"), date_param(o, "dateTo")
        for name in ("direction", "kind"):
            if text_param(o, name):
                query = query.filter(**{name: text_param(o, name)})
        if start is not None:
            query = query.filter(transaction_date__gte=start)
        if end is not None:
            query = query.filter(transaction_date__lte=end)
        total = query.count()
        rows = query.order_by("-transaction_date", "-id")[page * size : page * size + size]
        return page_response(o, [transaction_json(t) for t in rows], page, size, total)

    def post(self, request):
        """An income or expense paid on the spot"""
        caller = access.authenticate(request)
        body = required(body_of(request), "entry")
        e = {
            "account": typed(body, "accountId", Kind.UUID),
            "direction": typed(body, "direction", Kind.TEXT),
            "amount": typed(body, "amount", Kind.DECIMAL),
            "date": typed(body, "transactionDate", Kind.DATE),
            "description": typed(body, "description", Kind.TEXT),
            "category": typed(body, "categoryId", Kind.UUID),
            "cost_center": typed(body, "costCenterId", Kind.UUID),
            "partner": typed(body, "partnerId", Kind.UUID),
        }
        errs = Errors()
        if e["account"] is None:
            errs.add("accountId", "não deve ser nulo")
        check(errs, "direction", e["direction"], [NOT_NULL, pattern("credit|debit")])
        check(errs, "amount", e["amount"], MONEY)
        check(errs, "description", e["description"], [NOT_BLANK, max_len(255)])
        if e["category"] is None:
            errs.add("categoryId", "não deve ser nulo")
        errs.check()
        tenant = caller.allow("financial_transactions.create")
        with Tx(tenant, caller.user_id) as tx:
            service.require_account(tx, e["account"], "accountId")
            credit = e["direction"] == CREDIT
            service.require_category(tx, e["category"], "income" if credit else "expense", "categoryId")
            require(tx, models.CostCenter, e["cost_center"], "costCenterId", "Centro de custo não encontrado.")
            require(tx, Partner, e["partner"], "partnerId", "Parceiro não encontrado.")
            if e["date"] is not None and e["date"] > sao_paulo_today():
                raise problems.invalid("transactionDate", "A data não pode ser futura.")
            t = service.new_transaction(
                e["account"],
                CREDIT if credit else DEBIT,
                e["amount"],
                "manual",
                e["description"].strip(),
                transaction_date=e["date"],
                category_id=e["category"],
                cost_center_id=e["cost_center"],
                partner_id=e["partner"],
            )
            posted = service.post(tx, t)
        view = transaction_view(tenant, posted.id)
        return created(view, origin_of(request).url.rstrip("/") + "/" + str(posted.id))


class Transaction(View):
    def get(self, request, id):
        _, tenant, id_ = access.start_with_id(request, "financial_transactions.read", id)
        return ok(transaction_view(tenant, id_))


CASH_KINDS = ("transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment")


class Reverse(View):
    """Transfers are reversed by deleting them, and the cash session by its own actions"""

    def post(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        body = optional_object(body_of(request))
        description = typed(body, "description", Kind.TEXT)
        errs = Errors()
        check(errs, "description", description, [max_len(255)])
        errs.check()
        tenant = caller.allow("financial_transactions.reverse")
        with Tx(tenant, caller.user_id) as tx:
            original = service.lock_transaction(tx, id_)
            if original is None:
                raise problems.not_found()
            if original.kind in CASH_KINDS:
                message = "Lançamentos do caixa não são estornados aqui."
                if original.kind == "transfer":
                    message = "Exclua a transferência para estorná-la."
                raise problems.conflict("not_reversible", message)
            reversal = service.reverse(tx, original, (description or "").strip())
        return ok(transaction_view(tenant, reversal.id))


class Statement(View):
    """The statement of the days (the last 30 by default): the balance before them, the entries by
    date and the balance at the end"""

    def get(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        o = origin_of(request)
        start, end = date_param(o, "dateFrom"), date_param(o, "dateTo")
        tenant = caller.allow("financial_transactions.read")
        end = end or sao_paulo_today()
        start = start or end - timedelta(days=29)
        account = models.FinancialAccount.objects.of(tenant).filter(id=id_).first()
        if account is None:
            raise problems.not_found()
        if start > end:
            raise problems.invalid("dateFrom", "A data inicial deve ser até a final.")
        rows = models.FinancialTransaction.objects.of(tenant).filter(account_id=id_)
        signed = Case(When(direction=CREDIT, then=F("amount")), default=-F("amount"))
        before = rows.filter(transaction_date__lt=start).aggregate(total=Sum(signed))["total"] or Decimal(0)
        listed = list(
            rows.filter(transaction_date__gte=start, transaction_date__lte=end).order_by("transaction_date", "id")
        )
        credits = sum((amount(t.amount) for t in listed if t.direction == CREDIT), Decimal(0))
        debits = sum((amount(t.amount) for t in listed if t.direction != CREDIT), Decimal(0))
        opening = cents(amount(account.opening_balance) + amount(before))
        return ok(
            {
                "accountId": str(id_),
                "name": account.name,
                "dateFrom": start.isoformat(),
                "dateTo": end.isoformat(),
                "openingBalance": scaled(opening, 2),
                "credits": scaled(credits, 2),
                "debits": scaled(debits, 2),
                "closingBalance": scaled(opening + credits - debits, 2),
                "transactions": [transaction_json(t) for t in listed],
            }
        )


urlpatterns = [
    *routes("cost-centers", COST_CENTER),
    path("v1/financial-accounts/<str:id>/statement", Statement.as_view()),
    *routes("financial-accounts", ACCOUNT),
    path("v1/financial-categories/tree", CategoryTree.as_view()),
    *routes("financial-categories", CATEGORY),
    path("v1/financial-titles/<str:id>/cancel", CancelTitle.as_view()),
    *routes("financial-titles", TITLE),
    path("v1/financial-installments", Installments.as_view()),
    path("v1/financial-installments/settle-batch", SettleBatch.as_view()),
    path("v1/financial-installments/<str:id>", Installment.as_view()),
    path("v1/financial-installments/<str:id>/settle", Settle.as_view()),
    path("v1/financial-transactions", Transactions.as_view()),
    path("v1/financial-transactions/<str:id>", Transaction.as_view()),
    path("v1/financial-transactions/<str:id>/reverse", Reverse.as_view()),
    *routes("financial-transfers", TRANSFER),
]
