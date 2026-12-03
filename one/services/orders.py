"""
The service orders (docs/04 §9, §11.4), as the Go API's serviceorders.go: open, diagnosed, approved
by the customer, worked on, completed (parts out of the stock) and delivered (money in), or
cancelled. The order changes (header, equipments, items) until it is completed; the status moves
by the actions, each one recorded in the history. Without service_orders.view_all a user sees
only the orders assigned to or opened by them.
"""

from __future__ import annotations

from datetime import timedelta
from decimal import ROUND_HALF_UP, Decimal

from django.db.models import Exists, OuterRef, Q
from django.utils import timezone

from accounts.models import Membership
from core import documents, images, problems
from core.hooks import NoHooks
from core.http import date_param, flag
from core.spec import (
    NOT_BLANK,
    NOT_NULL,
    Child,
    Dec,
    F,
    Kind,
    Mode,
    Spec,
    decimal_min,
    digits,
    max_len,
    maximum,
    minimum,
    pattern,
    to_json,
)
from core.text import sao_paulo_today, start_of_day
from finance.service import amount
from registers.models import Partner, PaymentTerm, Product, Store, Warehouse
from services import models
from services.questions import check_answers
from stock import service as stock
from stock.service import Line

VIEW_ALL = "service_orders.view_all"
VIEW_COST = "products.view_cost"
# Who opens orders without connection (the desktop, the mobile): sends offlineAt
OFFLINE = "service_orders.offline"

DONE = ("completed", "delivered", "cancelled")
EDITABLE = ("open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts")
BOARD = ("open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed")
MONEY = (NOT_NULL, decimal_min("0"), digits(13, 2))
OPTIONAL = (decimal_min("0"), digits(13, 2))
ZERO2, ZERO4 = Decimal("0.00"), Decimal("0.0000")

# What POST /status may do; approved, completed and delivered have their own actions
TRANSITIONS = {
    "open": ("diagnosing", "in_progress", "cancelled"),
    "diagnosing": ("awaiting_approval", "in_progress", "cancelled"),
    "awaiting_approval": ("cancelled",),
    "approved": ("in_progress", "cancelled"),
    "in_progress": ("awaiting_parts", "cancelled"),
    "awaiting_parts": ("in_progress", "cancelled"),
    "completed": ("in_progress", "cancelled"),
}


def round_to(value, places: int) -> Decimal:
    return Decimal(value).quantize(Decimal(1).scaleb(-places), rounding=ROUND_HALF_UP)


def dec(value) -> Decimal:
    return value if isinstance(value, Decimal) else Decimal(0)


def blank(value) -> bool:
    return not isinstance(value, str) or not value.strip()


def unapplied(row: dict) -> bool:
    return row.get("kind") == "product" and not row.get("stockApplied")


def parts(order) -> list[Line]:
    """The parts (products) not yet out of the stock"""
    return [Line(row["productId"], dec(row.get("quantity"))) for row in order.children["items"] if unapplied(row)]


def require_member(tx, user, field_name: str) -> None:
    if not Membership.objects.of(tx.tenant).filter(user_id=user, status="active").exists():
        raise problems.invalid(field_name, "O usuário não é um membro ativo da empresa.")


def totals(tx, order) -> None:
    """item total = round2(quantity × price) − discount; subtotals by kind; total less the
    general discount"""
    rows = order.children["items"]
    ids = [row.get("productId") for row in rows if row.get("productId")]
    found = {
        p[0]: p[1:]
        for p in Product.objects.of(tx.tenant)
        .filter(id__in=ids)
        .values_list("id", "kind", "name", "sale_price", "active", "service_code")
    }
    products = services = Decimal(0)
    for i, row in enumerate(rows):
        field_name = f"items[{i}]"
        product = found.get(row.get("productId"))
        if product is None or not product[3]:
            raise problems.invalid(field_name + ".productId", "Produto não encontrado ou inativo.")
        kind, name, price = product[0], product[1], amount(product[2])
        if row.get("technicianId") is not None:
            require_member(tx, row["technicianId"], field_name + ".technicianId")
        row["line"] = i + 1
        kind = "service" if kind == "service" else "product"
        row["kind"] = kind
        row["serviceCode"] = (product[4] or None) if kind == "service" else None
        row["description"] = name if blank(row.get("description")) else row["description"].strip()
        if isinstance(row.get("unitPrice"), Decimal):
            price = row["unitPrice"]
        row["unitPrice"] = round_to(price, 2)
        discount = round_to(dec(row.get("discountAmount")), 2)
        row["discountAmount"] = discount
        gross = round_to(dec(row.get("quantity")) * price, 2)
        if discount > gross:
            raise problems.invalid(field_name + ".discountAmount", "O desconto não pode ser maior que o valor do item.")
        total = gross - discount
        row["total"] = round_to(total, 2)
        if kind == "service":
            services += total
        else:
            products += total
    discount = dec(order.get("discountAmount"))
    if discount > products + services:
        raise problems.invalid("discountAmount", "O desconto não pode ser maior que os itens.")
    order.set("subtotalProducts", round_to(products, 2))
    order.set("subtotalServices", round_to(services, 2))
    order.set("total", round_to(products + services - discount + dec(order.get("otherAmount")), 2))


def history(tx, order_id, from_status, to: str, notes=None) -> None:
    """Records a change of status"""
    text = notes.strip() if isinstance(notes, str) and notes.strip() else None
    models.ServiceOrderStatusHistory.objects.create(
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        service_order_id=order_id,
        from_status=from_status,
        to_status=to,
        notes=text,
        changed_at=tx.now,
    )


def move_to(tx, order, to: str, notes=None) -> None:
    """Moves the status, recording it"""
    history(tx, order.id, order.get("status"), to, notes)
    order.set("status", to)


def overdue(promised, status: str) -> bool:
    return promised is not None and promised < timezone.now() and status not in DONE


def histories(tenant: str, ids: list) -> dict:
    """The status changes of the orders, each in the order they happened"""
    found: dict = {id_: [] for id_ in ids}
    rows = (
        models.ServiceOrderStatusHistory.objects.of(tenant)
        .filter(service_order_id__in=ids)
        .order_by("service_order_id", "changed_at", "id")
    )
    for h in rows:
        found[h.service_order_id].append(
            {
                "id": str(h.id),
                "createdAt": to_json(Kind.INSTANT, h.created_at),
                "createdBy": str(h.created_by) if h.created_by else None,
                "serviceOrderId": str(h.service_order_id),
                "fromStatus": h.from_status,
                "toStatus": h.to_status,
                "notes": h.notes,
                "changedAt": to_json(Kind.INSTANT, h.changed_at),
            }
        )
    return found


def order_payments(tenant: str, ids: list) -> dict:
    """The payments of the delivery of the orders, with the name and the kind of the method"""
    found: dict = {id_: [] for id_ in ids}
    rows = (
        models.ServiceOrderPayment.objects.of(tenant)
        .filter(service_order_id__in=ids)
        .select_related("payment_method")
        .order_by("service_order_id", "id")
    )
    for p in rows:
        found[p.service_order_id].append(
            {
                "id": str(p.id),
                "paymentMethodId": str(p.payment_method_id),
                "paymentMethodName": p.payment_method.name,
                "paymentMethodKind": p.payment_method.kind,
                "amount": to_json(Kind.DECIMAL, p.amount.amount, 2),
                "installments": p.installments,
                "receivedAmount": None
                if p.received_amount is None
                else to_json(Kind.DECIMAL, p.received_amount.amount, 2),
                "authorizationCode": p.authorization_code,
                "cardBrand": p.card_brand,
                "pixTxid": p.pix_txid,
                "firstDueDate": p.first_due_date.isoformat() if p.first_due_date else None,
                "notes": p.notes,
            }
        )
    return found


def default_warehouse(tx, record, store) -> None:
    warehouses = Warehouse.objects.of(tx.tenant)
    if record.get("warehouseId") is None:
        found = warehouses.filter(store_id=store, is_default=True).order_by("id").values_list("id", flat=True).first()
        if found is None:
            raise problems.invalid("warehouseId", "A loja não tem depósito padrão.")
        record.set("warehouseId", found)
    stock.require_warehouse(tx, record.get("warehouseId"), "warehouseId")
    if not warehouses.filter(id=record.get("warehouseId"), store_id=store).exists():
        raise problems.invalid("warehouseId", "O depósito deve ser da loja da OS.")


class OrderHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if existing is not None:
            documents.require_editable(existing, *EDITABLE)
            record.set("attendantId", existing.get("attendantId"))
            # The technician changes by /assign
            record.set("technicianId", existing.get("technicianId"))
            record.set("offlineAt", existing.get("offlineAt"))
        elif documents.number(tx, record, "service_order"):
            record.set("status", "open")
            if record.get("attendantId") is None or not caller.can(VIEW_ALL):
                record.set("attendantId", caller.user_id)
            if record.get("technicianId") is not None:
                caller.require("service_orders.assign")
            record.set("openedAt", tx.now)
            offline_at = record.get("offlineAt")
            if offline_at is not None:
                # Opened without connection: who may (docs/13 §1)
                caller.require(OFFLINE)
                # A clock ahead of the server's is taken as now
                if offline_at > tx.now:
                    offline_at = tx.now
                    record.set("offlineAt", offline_at)
                record.set("openedAt", offline_at)
            for name in (
                "startedAt",
                "approvalStatus",
                "approvedAt",
                "approvedByName",
                "approvalChannel",
                "customerSignaturePath",
                "technicianSignaturePath",
                "salesOrderId",
            ):
                record.set(name, None)
            record.set("stockReserved", False)
        for name in ("completedAt", "deliveredAt", "cancelledAt", "cancelReason", "warrantyUntil"):
            record.set(name, None)
        record.set("paidAmount", ZERO2)
        for row in record.children["items"]:
            row["unitCost"] = ZERO4
            row["stockApplied"] = False
        customer = Partner.objects.of(tx.tenant).filter(id=record.get("customerId"), active=True).first()
        if customer is None:
            raise problems.invalid("customerId", "Cliente não encontrado.")
        if blank(record.get("contactName")):
            record.set("contactName", customer.name)
        store = record.get("storeId")
        if not Store.objects.of(tx.tenant).filter(id=store).exists():
            raise problems.invalid("storeId", "Loja não encontrada.")
        default_warehouse(tx, record, store)
        if record.get("technicianId") is not None:
            require_member(tx, record.get("technicianId"), "technicianId")
        term = record.get("paymentTermId")
        if term is not None and not PaymentTerm.objects.of(tx.tenant).filter(id=term).exists():
            raise problems.invalid("paymentTermId", "Condição de pagamento não encontrada.")
        check_answers(tx, record, existing)
        totals(tx, record)
        # While the work is on, the reservation follows the parts
        if existing is not None and existing.get("stockReserved"):
            stock.release(tx, existing.get("warehouseId"), parts(existing))
            stock.reserve(tx, record.get("warehouseId"), parts(record))

    def after_create(self, tx, record):
        history(tx, record.id, None, "open")

    def before_delete(self, tx, record):
        if record.get("status") != "open":
            raise problems.conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.")

    def preload(self, caller, records):
        ids = [r.id for r in records]
        found, paid = histories(caller.company(), ids), order_payments(caller.company(), ids)
        for r in records:
            r.preloaded = (found.get(r.id, []), paid.get(r.id, []))

    def present(self, caller, record, view):
        """Passwords only for the technician; costs need view_cost; the history and the
        signatures"""
        technician = caller.can(VIEW_ALL) or record.get("technicianId") == caller.user_id
        if not technician:
            for row in view.get("equipments", []):
                row["passwordHint"] = None
        if not caller.can(VIEW_COST):
            for row in view.get("items", []):
                row["unitCost"] = None
        view["customerSignatureUrl"] = images.url(record.get("customerSignaturePath"))
        view["technicianSignatureUrl"] = images.url(record.get("technicianSignaturePath"))
        view["overdue"] = overdue(record.get("promisedAt"), record.get("status"))
        loaded = getattr(record, "preloaded", None)
        if loaded is None:
            loaded = (
                histories(caller.company(), [record.id]).get(record.id, []),
                order_payments(caller.company(), [record.id]).get(record.id, []),
            )
        view["history"], view["payments"] = loaded

    def owner(self, caller):
        return None if caller.can(VIEW_ALL) else ["technicianId", "attendantId"]

    def filter(self, origin, queryset, tenant):
        for name, lookup, after in (
            ("openedFrom", "opened_at__gte", 0),
            ("openedTo", "opened_at__lt", 1),
            ("promisedFrom", "promised_at__gte", 0),
            ("promisedTo", "promised_at__lt", 1),
        ):
            day = date_param(origin, name)
            if day is not None:
                queryset = queryset.filter(**{lookup: start_of_day(day + timedelta(days=after))})
        if flag(origin, "overdue"):
            queryset = queryset.filter(promised_at__lt=timezone.now()).exclude(status__in=DONE)
        text = (origin.param("q") or "").strip()
        if text:
            equipment = models.ServiceOrderEquipment.objects.filter(
                Q(serial_number__unaccent__icontains=text)
                | Q(imei__unaccent__icontains=text)
                | Q(model__unaccent__icontains=text)
                | Q(equipment_type__unaccent__icontains=text),
                tenant_id=OuterRef("tenant_id"),
                service_order_id=OuterRef("id"),
            )
            customers = Partner.objects.of(tenant).filter(name__unaccent__icontains=text).values("id")
            queryset = queryset.filter(
                Q(code__unaccent__icontains=text)
                | Q(contact_name__unaccent__icontains=text)
                | Q(reported_issue__unaccent__icontains=text)
                | Q(customer_id__in=customers)
                | Exists(equipment)
            )
        return queryset


ORDER = Spec(
    entity="ServiceOrder",
    model=models.ServiceOrder,
    permission="service_orders",
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # OS-000001
        F("code").in_(Mode.READ_ONLY),
        F("status").in_(Mode.READ_ONLY).of(*models.STATUSES).or_("open"),
        F("priority").with_(NOT_NULL, pattern("|".join(models.PRIORITIES))).or_("normal"),
        F("customerId", Kind.UUID, attr="customer_id").with_(NOT_NULL),
        F("contactName").with_(max_len(255)),
        F("contactPhone").with_(max_len(20)),
        F("storeId", Kind.UUID, attr="store_id").with_(NOT_NULL),
        # The default warehouse of the store when not given
        F("warehouseId", Kind.UUID, attr="warehouse_id"),
        # Assigned with POST /assign (or on create)
        F("technicianId", Kind.UUID, attr="technician_id"),
        # Who opened it when not given
        F("attendantId", Kind.UUID, attr="attendant_id"),
        F("serviceLocation").with_(NOT_NULL, pattern("|".join(models.LOCATIONS))).or_("in_store"),
        F("serviceAddress", Kind.JSON),
        F("openedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("promisedAt", Kind.INSTANT),
        F("startedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("completedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("deliveredAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelledAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelReason").in_(Mode.READ_ONLY),
        # When it was opened at a counter without connection (the desktop, docs/12 §4.3): taken on
        # create only, it gives the openedAt
        F("offlineAt", Kind.INSTANT),
        # What the customer reported
        F("reportedIssue").with_(NOT_BLANK, max_len(5000)),
        F("diagnosis").with_(max_len(5000)),
        F("solution").with_(max_len(5000)),
        F("internalNotes").with_(max_len(5000)),
        # Printed
        F("customerNotes").with_(max_len(5000)),
        # pending (awaiting the customer), approved or rejected
        F("approvalStatus").in_(Mode.READ_ONLY),
        F("approvedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("approvedByName").in_(Mode.READ_ONLY),
        # presencial, whatsapp, telefone, email
        F("approvalChannel").in_(Mode.READ_ONLY),
        F("warrantyDays", Kind.INT).with_(NOT_NULL, minimum(0), maximum(3650)).or_(90),
        F("warrantyUntil", Kind.DATE).in_(Mode.READ_ONLY),
        # Σ totals of the parts and of the services
        Dec("subtotalProducts", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("subtotalServices", 2).in_(Mode.READ_ONLY).value("0.00"),
        # General discount
        Dec("discountAmount", 2).with_(*MONEY).or_("0.00"),
        Dec("otherAmount", 2).with_(*MONEY).or_("0.00"),
        # subtotalProducts + subtotalServices − discountAmount + otherAmount
        Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("paidAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        # The parts are reserved while the work is on (in_progress, awaiting_parts)
        F("stockReserved", Kind.BOOL).in_(Mode.READ_ONLY).value(False),
        F("customerSignaturePath").in_(Mode.READ_ONLY),
        F("technicianSignaturePath").in_(Mode.READ_ONLY),
        # When invoiced as a sale (not made by the API yet)
        F("salesOrderId", Kind.UUID, attr="sales_order_id").in_(Mode.READ_ONLY),
        F("paymentTermId", Kind.UUID, attr="payment_term_id"),
    ],
    children=[
        # An equipment left for the service
        Child(
            "equipments",
            models.ServiceOrderEquipment,
            "service_order",
            [
                F("equipmentType").with_(NOT_BLANK, max_len(100)),
                F("brand").with_(max_len(100)),
                F("model").with_(max_len(100)),
                F("serialNumber").with_(max_len(100)),
                F("imei").with_(max_len(20)),
                F("accessories").with_(max_len(1000)),
                F("condition").with_(max_len(1000)),
                # Unlock password or pattern: shown only to the technician (and view_all)
                F("passwordHint").with_(max_len(255)),
                F("notes").with_(max_len(5000)),
            ],
            rules=(max_len(50),),
        ),
        # A part (product) or a service; services are products of kind service
        Child(
            "items",
            models.ServiceOrderItem,
            "service_order",
            [
                F("line", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("kind").in_(Mode.READ_ONLY).value("product").of("product", "service"),
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                F("description").with_(max_len(255)),
                # The código de tributação nacional of the service when the item was saved (docs/11 §11.2)
                F("serviceCode").in_(Mode.READ_ONLY),
                Dec("quantity", 4).with_(NOT_NULL, decimal_min("0", False), digits(11, 4)),
                # The current price of the product when not given
                Dec("unitPrice", 2).with_(*OPTIONAL),
                Dec("discountAmount", 2).with_(*OPTIONAL).value("0.00"),
                Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
                # Average cost when the part went out
                Dec("unitCost", 4).in_(Mode.READ_ONLY).value("0.0000"),
                F("technicianId", Kind.UUID, attr="technician_id"),
                # The part already left the stock (on completion)
                F("stockApplied", Kind.BOOL).in_(Mode.READ_ONLY).value(False),
            ],
            order=("line", "id"),
            rules=(max_len(500),),
        ),
        # The questionnaire of the opening (services.questions): the answer to a question of the
        # company, with the text and the type of the question when it was answered
        Child(
            "answers",
            models.ServiceOrderAnswer,
            "service_order",
            [
                F("line", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("questionId", Kind.UUID, attr="question_id").with_(NOT_NULL),
                F("question", attr="question_text").in_(Mode.READ_ONLY).value(""),
                F("answerType").in_(Mode.READ_ONLY).value("text").of(*models.ANSWER_TYPES),
                # A yes_no is answered Sim or Não; a choice, one of the options
                F("answer").with_(max_len(2000)),
            ],
            order=("line", "id"),
            rules=(max_len(100),),
        ),
    ],
    # q is handled by the filter: it also looks in the customer and the equipments
    extra=["q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue"],
    hooks=OrderHooks(),
    # The desktop sends the orders it opened offline again until it gets an answer
    client_ids=True,
)

EQUIPMENTS, ITEMS, ANSWERS = ORDER.children


def today_plus(days: int):
    return sao_paulo_today() + timedelta(days=max(days, 0))
