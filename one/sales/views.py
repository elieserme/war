"""The actions of a sale, the cart of the POS, the duplicate and the printed sale (Go's sales.go)"""

from datetime import UTC, datetime, timedelta
from types import SimpleNamespace

from django.urls import path

from core import access, documents, problems, resources
from core.audit import Tx
from core.http import body_of, created, ok, origin_of, required
from core.ids import new_id
from core.resources import View, routes
from core.spec import NOT_BLANK, Child, Errors, Kind, check, check_rows, max_len, read_rows, typed
from core.text import sao_paulo_today
from registers.models import PaymentMethod
from sales import contracts, printing
from sales.orders import (
    EDITABLE,
    ORDER,
    PAYMENTS,
    QUOTE_VALIDITY_DAYS,
    VIEW_COST,
    cancel_completed,
    complete,
    compute,
    dec,
    hide_cost,
    quote_expired,
    release,
    reserve,
    round2,
)


def action_view(permission: str, body):
    """POST /{id}/<action>: body(action) on a sale the caller can see"""

    class ActionView(View):
        def post(self, request, id):
            return documents.run(request, id, ORDER, permission, body)

    return ActionView.as_view()


def quote(a: documents.Action) -> None:
    """draft → quote"""
    if a.status != "draft":
        raise documents.invalid_status(a.status, "orçar")
    a.record.set("status", "quote")
    if a.record.get("validUntil") is None:
        a.record.set("validUntil", sao_paulo_today() + timedelta(days=QUOTE_VALIDITY_DAYS))


def review(a: documents.Action) -> None:
    """A sale made offline that took more stock than there was, checked (docs/12 §4.2): stockReview
    back to false; again on one already checked, the sale as it is"""
    a.record.set("stockReview", False)


def confirm(a: documents.Action) -> None:
    """draft or quote → confirmed, reserving the stock"""
    if a.status not in ("draft", "quote"):
        raise documents.invalid_status(a.status, "confirmar")
    quote_expired(a.record)
    reserve(a.tx, a.record)
    a.record.set("status", "confirmed")
    a.record.set("confirmedAt", a.tx.now)


def replacing_rows(child: Child, value, present: bool) -> list[dict]:
    """The rows of a list that replaces the child's (new ids): 422 when null"""
    if not present or value is None:
        raise problems.invalid(child.name, "não deve ser nulo")
    rows = read_rows(child, value)
    errs = Errors()
    check_rows(child, rows, errs)
    errs.check()
    for row in rows:
        row["id"] = None
    return rows


class Complete(View):
    """The payments given replace the sale's; without them, the sale's are used"""

    def post(self, request, id):
        access.authenticate(request)
        body = body_of(request)

        def run(a: documents.Action) -> None:
            current = a.status
            if current not in EDITABLE:
                raise documents.invalid_status(current, "concluir")
            if body is not None:
                # Not an object: as a body without payments
                given = body if isinstance(body, dict) else {}
                a.record.children["payments"] = replacing_rows(PAYMENTS, given.get("payments"), "payments" in given)
            complete(a.tx, a.record, current == "confirmed")

        return documents.run(request, id, ORDER, "sales.complete", run)


def read_reason(request) -> str:
    """The reason of a cancel body: not blank, at most 1000"""
    body = required(body_of(request), "cancel")
    reason = typed(body, "reason", Kind.TEXT)
    errs = Errors()
    check(errs, "reason", reason, [NOT_BLANK, max_len(1000)])
    errs.check()
    return reason.strip()


class Cancel(View):
    """→ cancelled, undoing the reservation or the completion"""

    def post(self, request, id):
        access.authenticate(request)
        reason = read_reason(request)

        def run(a: documents.Action) -> None:
            match a.status:
                case "draft" | "quote" | "expired":
                    pass
                case "confirmed":
                    release(a.tx, a.record)
                case "completed":
                    cancel_completed(a.tx, a.record)
                case status:
                    raise documents.invalid_status(status, "cancelar")
            a.record.set("status", "cancelled")
            a.record.set("cancelledAt", a.tx.now)
            a.record.set("cancelReason", reason)

        return documents.run(request, id, ORDER, "sales.cancel", run)


COPIED = (
    "channel",
    "customerId",
    "customerName",
    "customerDocument",
    "storeId",
    "warehouseId",
    "paymentTermId",
    "discountPercent",
    "generalDiscountAmount",
    "freightAmount",
    "otherAmount",
    "shippingAddress",
    "notes",
    "internalNotes",
)
COPIED_ITEM = ("productId", "quantity", "discountPercent", "discountAmount", "commissionPercent", "notes")


class Duplicate(View):
    """A new draft with the items at the current prices"""

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "sales.create", id)
        with Tx(tenant, caller.user_id) as tx:
            original = resources.find(ORDER, tenant, id_)
            if original is None:
                raise problems.not_found()
            resources.require_visible(caller, original)
            order = ORDER.empty()
            order.id = new_id()
            for name in COPIED:
                order.set(name, original.get(name))
            if dec(original.get("discountPercent")) > 0:
                order.set("generalDiscountAmount", None)
            for each in original.children["items"]:
                row = ORDER.children[0].row()
                row["id"] = new_id()
                for name in COPIED_ITEM:
                    row[name] = each.get(name)
                if dec(each.get("discountPercent")) > 0:
                    row["discountAmount"] = None
                order.children["items"].append(row)
            ORDER.hooks.validate(tx, caller, order, None)
            resources.insert(tx, order)
        view = resources.answer(caller, ORDER, order.id)
        return created(view, origin_of(request).base + "/v1/sales-orders/" + str(order.id))


class Calculate(View):
    """The cart of the POS: the totals of the sale, nothing saved"""

    def post(self, request):
        caller = access.authenticate(request)
        order = resources.read_body(ORDER, request)
        tenant = caller.allow("sales.create")
        compute(SimpleNamespace(tenant=tenant), order)
        view = order.view()
        if not caller.can(VIEW_COST):
            hide_cost(view)
        return ok(view)


def money_text(value):
    return f"{round2(value):.2f}" if value is not None else None


class Print(View):
    """The data of the printed sale"""

    def get(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "sales.read", id)
        order = resources.find(ORDER, tenant, id_)
        if order is None:
            raise problems.not_found()
        resources.require_visible(caller, order)
        email, phone = printing.contact(tenant, order.get("customerId"))
        methods = dict(PaymentMethod.objects.of(tenant).values_list("id", "name"))
        payments = [
            {
                "method": methods.get(row.get("paymentMethodId")),
                "amount": money_text(row.get("amount")),
                "installments": row.get("installments"),
                "receivedAmount": money_text(row.get("receivedAmount")),
            }
            for row in order.children["payments"]
        ]
        customer = printing.customer(order.get("customerName"), order.get("customerDocument"), email, phone)
        return ok(
            {
                "company": printing.company_party(tenant),
                "store": printing.store_party(tenant, order.get("storeId")),
                "customer": customer,
                "order": resources.present(caller, order),
                "payments": payments,
                "totalInWords": printing.in_words(dec(order.get("total"))),
                "contract": contracts.filled(tenant, contracts.SALE, contract_values(tenant, order, payments)),
            }
        )


def contract_values(tenant: str, order, payments: list[dict]) -> dict[str, str]:
    """The fields of the contract of sale (docs/04 §8.1): the company, the store, the customer (as on
    the sale: consumer final without one) and the sale"""
    values: dict[str, str] = {}
    contracts.today(datetime.now(UTC), values)
    contracts.company(tenant, values)
    contracts.store(tenant, order.get("storeId"), values)
    contracts.customer(tenant, order.get("customerId"), values)
    # The name and the document on the sale
    if order.get("customerName"):
        values["cliente.nome"] = order.get("customerName")
    elif not values.get("cliente.nome"):
        values["cliente.nome"] = "Consumidor final"
    if order.get("customerDocument"):
        values["cliente.documento"] = contracts.document(order.get("customerDocument"))
    values["venda.numero"] = order.get("code") or ""
    values["venda.data"] = contracts.day(order.get("issueDate"))
    values["venda.entrega"] = contracts.day(order.get("deliveryDate"))
    items = []
    for row in order.children["items"]:
        quantity = format(dec(row.get("quantity")).normalize(), "f").replace(".", ",")
        items.append(" ".join(f"{quantity} {row.get('unitCode') or ''} {row.get('description') or ''}".split()))
    values["venda.itens"] = "; ".join(items)
    methods = []
    for payment in payments:
        name = payment["method"] or ""
        if (payment["installments"] or 0) > 1:
            name += f" em {payment['installments']}x"
        methods.append(f"{name.strip()}: {contracts.money(payment['amount'])}")
    values["venda.pagamento"] = "; ".join(methods)
    values["venda.total"] = contracts.money(dec(order.get("total")))
    values["venda.total_extenso"] = printing.in_words(dec(order.get("total")))
    return values


urlpatterns = [
    path("v1/sales-orders/calculate", Calculate.as_view()),
    path("v1/sales-orders/<str:id>/quote", action_view("sales.update", quote)),
    path("v1/sales-orders/<str:id>/confirm", action_view("sales.update", confirm)),
    path("v1/sales-orders/<str:id>/complete", Complete.as_view()),
    path("v1/sales-orders/<str:id>/cancel", Cancel.as_view()),
    path("v1/sales-orders/<str:id>/review", action_view("sales.update", review)),
    path("v1/sales-orders/<str:id>/duplicate", Duplicate.as_view()),
    path("v1/sales-orders/<str:id>/print", Print.as_view()),
    *routes("sales-orders", ORDER),
]
