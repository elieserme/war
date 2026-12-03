"""The actions of a service order, its board and its printed form (Go's serviceorders.go)"""

from __future__ import annotations

import base64
import binascii
import re
from datetime import UTC, datetime

from django.db.models import Count, F, Window
from django.db.models.functions import RowNumber
from django.urls import path

from core import access, documents, images, problems, resources
from core.audit import Tx
from core.http import body_of, ok, required
from core.ids import path_id
from core.resources import View, routes
from core.spec import NOT_NULL, Errors, Kind, check, check_rows, max_len, maximum, minimum, pattern, read_rows, typed
from core.text import sao_paulo_today
from finance import service as finance
from registers.models import Partner, Product
from sales import charges, contracts, printing
from sales.orders import PAYMENTS
from sales.views import read_reason, replacing_rows
from services import models
from services.orders import (
    BOARD,
    EDITABLE,
    ORDER,
    TRANSITIONS,
    VIEW_ALL,
    dec,
    history,
    move_to,
    overdue,
    parts,
    require_member,
    round_to,
    today_plus,
    totals,
    unapplied,
)
from stock import service as stock
from stock.service import IN, OUT, Line, source_of


def body_object(request, name: str) -> dict:
    return required(body_of(request), name)


def warehouse(order):
    return order.get("warehouseId")


def replace(child_index: int):
    """PUT /{id}/items or /equipments: a part of the order with the checks of a PUT"""
    child = ORDER.children[child_index]

    class Replace(View):
        def put(self, request, id):
            access.authenticate(request)
            given = body_object(request, child.name)
            rows = replacing_rows(child, given.get(child.name), child.name in given)

            def run(a: documents.Action) -> None:
                if a.status not in EDITABLE:
                    raise documents.invalid_status(a.status, "alterar")
                before = parts(a.record)
                a.record.children[child.name] = rows
                totals(a.tx, a.record)
                if a.record.get("stockReserved"):
                    stock.release(a.tx, warehouse(a.record), before)
                    stock.reserve(a.tx, warehouse(a.record), parts(a.record))

            return documents.run(request, id, ORDER, "service_orders.update", run)

    return Replace.as_view()


class Assign(View):
    def post(self, request, id):
        access.authenticate(request)
        technician = typed(body_object(request, "assign"), "technicianId", Kind.UUID)
        if technician is None:
            raise problems.invalid("technicianId", "não deve ser nulo")

        def run(a: documents.Action) -> None:
            if a.status in ("delivered", "cancelled"):
                raise documents.invalid_status(a.status, "atribuir")
            require_member(a.tx, technician, "technicianId")
            a.record.set("technicianId", technician)

        return documents.run(request, id, ORDER, "service_orders.assign", run)


def return_parts(tx, order) -> None:
    """The parts that left the stock come back at the cost they left with"""
    applied = [
        Line(row["productId"], dec(row.get("quantity")), row.get("unitCost"))
        for row in order.children["items"]
        if row.get("stockApplied")
    ]
    stock.move_lines(tx, warehouse(order), IN, source_of("service_order_return", "service_order", order.id), applied)
    for row in order.children["items"]:
        row["stockApplied"] = False


def cancel(request, id, reason: str):
    """Any status before delivered → cancelled"""

    def run(a: documents.Action) -> None:
        if a.status in ("delivered", "cancelled"):
            raise documents.invalid_status(a.status, "cancelar")
        order = a.record
        if order.get("stockReserved"):
            stock.release(a.tx, warehouse(order), parts(order))
            order.set("stockReserved", False)
        return_parts(a.tx, order)
        text = reason.strip()
        order.set("cancelledAt", a.tx.now)
        order.set("cancelReason", text)
        move_to(a.tx, order, "cancelled", text)

    return documents.run(request, id, ORDER, "service_orders.cancel", run)


class Cancel(View):
    def post(self, request, id):
        access.authenticate(request)
        return cancel(request, id, read_reason(request))


class Status(View):
    """The transitions of docs/04 §11.4 that need no data: into in_progress the parts are reserved
    (and startedAt set the first time); reopening a completed order brings its parts back to the
    stock and needs service_orders.complete; cancelled is /cancel"""

    def post(self, request, id):
        access.authenticate(request)
        body = body_object(request, "status")
        to = typed(body, "status", Kind.TEXT)
        notes = typed(body, "notes", Kind.TEXT)
        errs = Errors()
        check(
            errs, "status", to, [NOT_NULL, pattern("diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled")]
        )
        check(errs, "notes", notes, [max_len(1000)])
        errs.check()
        if to == "cancelled":
            return cancel(request, id, notes if notes and notes.strip() else "Cancelada")

        def run(a: documents.Action) -> None:
            source = a.status
            if to not in TRANSITIONS.get(source, ()):
                raise problems.conflict("invalid_transition", f"A OS não vai de {source} para {to}.")
            order = a.record
            if source == "completed":
                a.caller.require("service_orders.complete")
                return_parts(a.tx, order)
                order.set("completedAt", None)
                order.set("warrantyUntil", None)
            if to == "in_progress":
                if order.get("startedAt") is None:
                    order.set("startedAt", a.tx.now)
                if not order.get("stockReserved"):
                    stock.reserve(a.tx, warehouse(order), parts(order))
                    order.set("stockReserved", True)
            if to == "awaiting_approval":
                order.set("approvalStatus", "pending")
            move_to(a.tx, order, to, notes)

        return documents.run(request, id, ORDER, "service_orders.update", run)


class Approval(View):
    """The customer's answer to the quote"""

    def post(self, request, id):
        access.authenticate(request)
        body = body_object(request, "approval")
        approved = typed(body, "approved", Kind.BOOL)
        by = typed(body, "approvedByName", Kind.TEXT)
        channel = typed(body, "channel", Kind.TEXT)
        errs = Errors()
        if approved is None:
            errs.add("approved", "não deve ser nulo")
        check(errs, "approvedByName", by, [max_len(255)])
        check(errs, "channel", channel, [pattern("presencial|whatsapp|telefone|email")])
        errs.check()

        def run(a: documents.Action) -> None:
            current = a.status
            if current != "awaiting_approval":
                raise documents.invalid_status(current, "aprovar")
            order = a.record
            order.set("approvalStatus", "approved" if approved else "rejected")
            order.set("approvedAt", a.tx.now)
            order.set("approvedByName", by)
            order.set("approvalChannel", channel)
            # Rejected, it stays waiting: it is completed with what was done (the diagnosis fee)
            if approved:
                move_to(a.tx, order, "approved", "Aprovada por " + (by if by is not None else "cliente"))
            else:
                history(a.tx, order.id, current, current, "Orçamento recusado")

        return documents.run(request, id, ORDER, "service_orders.update", run)


class Complete(View):
    """Takes the parts out of the stock: → completed"""

    def post(self, request, id):
        access.authenticate(request)
        body = body_object(request, "complete")
        diagnosis = typed(body, "diagnosis", Kind.TEXT)
        solution = typed(body, "solution", Kind.TEXT)
        days = typed(body, "warrantyDays", Kind.INT)
        errs = Errors()
        check(errs, "diagnosis", diagnosis, [max_len(5000)])
        check(errs, "solution", solution, [max_len(5000)])
        check(errs, "warrantyDays", days, [minimum(0), maximum(3650)])
        errs.check()

        def run(a: documents.Action) -> None:
            order, tx = a.record, a.tx
            current = a.status
            rejected = current == "awaiting_approval" and order.get("approvalStatus") == "rejected"
            if current != "in_progress" and not rejected:
                raise documents.invalid_status(current, "concluir")
            if diagnosis is not None:
                order.set("diagnosis", diagnosis)
            if solution is not None:
                order.set("solution", solution)
            if days is not None:
                order.set("warrantyDays", days)

            def blank(name: str) -> bool:
                value = order.get(name)
                return not isinstance(value, str) or not value.strip()

            if blank("diagnosis") and blank("solution"):
                raise problems.invalid("solution", "Informe o diagnóstico ou a solução.")
            if order.get("stockReserved"):
                stock.release(tx, warehouse(order), parts(order))
                order.set("stockReserved", False)
            pieces = [row for row in order.children["items"] if unapplied(row)]
            source = source_of("service_order", "service_order", order.id)
            moved = stock.move_lines(tx, warehouse(order), OUT, source, parts(order)) or []
            for n, row in enumerate(pieces):
                if n < len(moved) and moved[n] is not None:
                    cost = moved[n].unit_cost
                else:
                    found = (
                        Product.objects.of(tx.tenant).filter(id=row["productId"]).values_list("average_cost", flat=True)
                    )
                    cost = finance.amount(found.first())
                row["unitCost"] = round_to(cost, 4)
                row["stockApplied"] = True
            order.set("completedAt", tx.now)
            order.set("warrantyUntil", today_plus(order.get("warrantyDays") or 0))
            move_to(tx, order, "completed")

        return documents.run(request, id, ORDER, "service_orders.complete", run)


def deliver_work(tx, order, term, rows: list) -> None:
    """Delivers a completed order: payments covering the total or a payment term (one
    receivable), with the rules of the sale (docs/04 §11.3), in the category of what weighs more
    (services or parts). The payments are kept in service_order_payment (docs/11 §11.1), for the
    NF-e of the parts"""
    payments = charges.payments_of(rows)
    if order.get("status") != "completed":
        raise documents.invalid_status(order.get("status"), "entregar")
    services, products = dec(order.get("subtotalServices")), dec(order.get("subtotalProducts"))
    category = finance.SERVICES_CATEGORY if services >= products else finance.SALES_CATEGORY
    total = dec(order.get("total"))
    charge = charges.Charge(
        "service_order",
        order.id,
        "OS " + order.get("code"),
        order.get("customerId"),
        order.get("storeId"),
        sao_paulo_today(),
        term or order.get("paymentTermId"),
        total,
        category,
    )
    if not payments and total > 0:
        installments, found = None, False
        if charge.payment_term is not None:
            installments, found = finance.term_installments(tx, charge.payment_term)
        if not found:
            raise problems.invalid("payments", "Informe os pagamentos ou a condição de pagamento.")
        charges.receivable(tx, charge, installments)
    elif payments:
        checked = charges.check_payments(tx, charge, payments)
        charges.collect(tx, charge, payments, checked)
        keep_payments(tx, order.id, rows)
    order.set("paidAmount", round_to(total, 2))
    order.set("deliveredAt", tx.now)
    move_to(tx, order, "delivered")


def keep_payments(tx, order_id, rows: list) -> None:
    """Writes the payments of the delivery, with the columns of the payments of a sale"""
    for row in rows:
        models.ServiceOrderPayment.objects.create(
            tenant_id=tx.tenant,
            created_at=tx.now,
            created_by=tx.actor,
            service_order_id=order_id,
            payment_method_id=row.get("paymentMethodId"),
            amount=row.get("amount"),
            installments=row.get("installments") or 1,
            received_amount=row.get("receivedAmount"),
            authorization_code=row.get("authorizationCode"),
            card_brand=row.get("cardBrand"),
            pix_txid=row.get("pixTxid"),
            first_due_date=row.get("firstDueDate"),
            notes=row.get("notes"),
        )


def lock(caller, tx, id_):
    """The order in the transaction, locked, for the signature swaps"""
    order = resources.find(ORDER, tx.tenant, id_, lock=True)
    if order is None:
        raise problems.not_found()
    resources.require_visible(caller, order)
    return order


DATA_URL = re.compile(r"^data:image/[a-z]+;base64,")


class Deliver(View):
    def post(self, request, id):
        caller = access.authenticate(request)
        body = body_object(request, "deliver")
        term = typed(body, "paymentTermId", Kind.UUID)
        signature = typed(body, "signature", Kind.TEXT)
        rows = read_rows(PAYMENTS, body.get("payments"))
        errs = Errors()
        check_rows(PAYMENTS, rows, errs)
        errs.check()
        id_ = path_id(id)
        tenant = caller.allow("service_orders.complete")
        data = None
        if signature is not None and signature.strip():
            try:
                data = base64.b64decode(DATA_URL.sub("", signature.strip()), validate=True)
            except binascii.Error, ValueError:
                raise problems.invalid("signature", "A assinatura deve ser uma imagem PNG em base64.") from None

        def deliver_in(key):
            with Tx(tenant, caller.user_id) as tx:
                existing = lock(caller, tx, id_)
                order = existing.clone()
                deliver_work(tx, order, term, rows)
                previous = None
                if data is not None:
                    previous = existing.get("customerSignaturePath")
                    order.set("customerSignaturePath", key)
                resources.write(tx, existing, order)
            return previous

        if data is None:
            deliver_in(None)
        else:
            images.replace(f"{tenant}/service-orders/{id_}/signature", data, deliver_in)
        return ok(resources.answer(caller, ORDER, id_))


class Signature(View):
    """The PNG of the customer's or the technician's signature"""

    def put(self, request, id):
        caller = access.authenticate(request)
        data, fields = images.upload_parts(request)
        id_ = path_id(id)
        caller.require("service_orders.update")
        names = {"customer": "customerSignaturePath", "technician": "technicianSignaturePath"}
        name = names.get(fields.get("kind", ""))
        if name is None:
            raise problems.invalid("kind", "Informe customer ou technician.")
        tenant = caller.company()

        def swap(key):
            with Tx(tenant, caller.user_id) as tx:
                existing = lock(caller, tx, id_)
                if existing.get("status") == "cancelled":
                    raise documents.invalid_status("cancelled", "assinar")
                order = existing.clone()
                order.set(name, key)
                resources.write(tx, existing, order)
            return existing.get(name)

        images.replace(f"{tenant}/service-orders/{id_}/signature", data, swap)
        return ok(resources.answer(caller, ORDER, id_))


class Board(View):
    """The open orders by status (50 of each), with the counts"""

    def get(self, request):
        caller, tenant = access.start(request, ORDER.action("read"))
        query = models.ServiceOrder.objects.of(tenant)
        if not caller.can(VIEW_ALL):
            from django.db.models import Q

            query = query.filter(Q(technician_id=caller.user_id) | Q(attendant_id=caller.user_id))
        counts = dict(query.values_list("status").annotate(n=Count("id")).values_list("status", "n"))
        ordering = (F("promised_at").asc(nulls_last=True), F("number").asc())
        cards = (
            query.filter(status__in=BOARD)
            .annotate(position=Window(RowNumber(), partition_by=[F("status")], order_by=ordering))
            .filter(position__lte=50)
            .order_by(*ordering)
            .values("id", "code", "priority", "customer_id", "technician_id", "promised_at", "status", "total")
        )
        names = {}
        orders: dict[str, list] = {s: [] for s in BOARD}
        rows = list(cards)
        if rows:
            ids = {r["customer_id"] for r in rows}
            names = dict(Partner.objects.of(tenant).filter(id__in=ids).values_list("id", "name"))
        from core.spec import to_json

        for r in rows:
            orders[r["status"]].append(
                {
                    "id": str(r["id"]),
                    "code": r["code"],
                    "priority": r["priority"],
                    "customerId": str(r["customer_id"]),
                    "customerName": names.get(r["customer_id"]),
                    "technicianId": str(r["technician_id"]) if r["technician_id"] else None,
                    "promisedAt": to_json(Kind.INSTANT, r["promised_at"]),
                    "overdue": overdue(r["promised_at"], r["status"]),
                    "total": to_json(Kind.DECIMAL, round_to(finance.amount(r["total"]), 2)),
                }
            )
        return ok([{"status": s, "count": counts.get(s, 0), "orders": orders[s]} for s in BOARD])


class Print(View):
    """The data of the printed order (entry and delivery)"""

    def get(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, ORDER.action("read"), id)
        order = resources.find(ORDER, tenant, id_)
        if order is None:
            raise problems.not_found()
        resources.require_visible(caller, order)
        partner = Partner.objects.of(tenant).filter(id=order.get("customerId")).first()
        values = contract_values(tenant, order)
        customer = None
        if partner is not None:
            phone = order.get("contactPhone") or partner.phone or partner.mobile
            address = values.get("cliente.endereco") or None
            customer = printing.party(partner.name, partner.document, partner.email, phone, address)
        return ok(
            {
                "company": printing.company_party(tenant),
                "store": printing.store_party(tenant, order.get("storeId")),
                "customer": customer,
                "order": resources.present(caller, order),
                "totalInWords": printing.in_words(dec(order.get("total"))),
                "contract": contracts.filled(tenant, contracts.SERVICE_ORDER, values),
            }
        )


def contract_values(tenant: str, order) -> dict[str, str]:
    """The fields of the contract of provision of services (docs/04 §8.1): the company, the store,
    the customer and the order"""
    values: dict[str, str] = {}
    contracts.today(datetime.now(UTC), values)
    contracts.company(tenant, values)
    contracts.store(tenant, order.get("storeId"), values)
    contracts.customer(tenant, order.get("customerId"), values)
    if order.get("contactPhone") and not values.get("cliente.telefone"):
        values["cliente.telefone"] = contracts.phone(order.get("contactPhone"))
    values["os.numero"] = order.get("code") or ""
    values["os.abertura"] = contracts.moment(order.get("openedAt"))
    values["os.previsao"] = contracts.day(order.get("promisedAt"))
    values["os.problema"] = order.get("reportedIssue") or ""
    equipments = []
    for row in order.children["equipments"]:
        equipment = " ".join(
            (row.get(name) or "").strip()
            for name in ("equipmentType", "brand", "model")
            if (row.get(name) or "").strip()
        )
        marks = []
        if row.get("serialNumber"):
            marks.append("série " + row.get("serialNumber"))
        if row.get("imei"):
            marks.append("IMEI " + row.get("imei"))
        if marks:
            equipment += f" ({', '.join(marks)})"
        equipments.append(equipment)
    values["os.equipamentos"] = "; ".join(equipments)
    if order.get("warrantyDays") is not None:
        values["os.garantia_dias"] = str(order.get("warrantyDays"))
    values["os.total"] = contracts.money(dec(order.get("total")))
    values["os.total_extenso"] = printing.in_words(dec(order.get("total")))
    return values


urlpatterns = [
    path("v1/service-orders/board", Board.as_view()),
    path("v1/service-orders/<str:id>/items", replace(1)),
    path("v1/service-orders/<str:id>/equipments", replace(0)),
    path("v1/service-orders/<str:id>/assign", Assign.as_view()),
    path("v1/service-orders/<str:id>/status", Status.as_view()),
    path("v1/service-orders/<str:id>/approval", Approval.as_view()),
    path("v1/service-orders/<str:id>/complete", Complete.as_view()),
    path("v1/service-orders/<str:id>/deliver", Deliver.as_view()),
    path("v1/service-orders/<str:id>/cancel", Cancel.as_view()),
    path("v1/service-orders/<str:id>/signature", Signature.as_view()),
    path("v1/service-orders/<str:id>/print", Print.as_view()),
    *routes("service-orders", ORDER),
]
