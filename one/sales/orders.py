"""
The sales (docs/04 §8, §11.1, §11.3), as the Go API's sales/sales.go: draft, quote, confirmed
(stock reserved), completed (stock out, money in) or cancelled/expired. Items and payments change
while draft, quote or confirmed (the reservation follows); POST with "complete": true creates and
completes it at once (POS, mobile). Without sales.view_all a seller only sees their own sales.

    action    from                              to         what else happens
    quote     draft                             quote      validUntil set (QUOTE_VALIDITY_DAYS)
    confirm   draft, quote                      confirmed  the stock is reserved
    complete  draft, quote, confirmed           completed  the stock goes out and the payments
                                                           are taken (complete)
    cancel    draft, quote, expired, confirmed  cancelled  a reservation is released; a
              completed (CANCEL_WINDOW_DAYS)               completed sale has its stock and
                                                           money undone (cancel_completed)

A quote whose validUntil passed becomes expired by an hourly job (sales.tasks.expire_quotes).
"""

from __future__ import annotations

from datetime import timedelta
from decimal import ROUND_DOWN, ROUND_HALF_EVEN, ROUND_HALF_UP, Decimal

from django.utils import timezone

from core import documents, problems
from core.hooks import NoHooks
from core.http import date_param
from core.ids import new_id
from core.spec import (
    NOT_EMPTY,
    NOT_NULL,
    Child,
    Dec,
    F,
    Kind,
    Mode,
    Spec,
    decimal_max,
    decimal_min,
    digits,
    max_len,
    maximum,
    minimum,
    pattern,
)
from core.text import SAO_PAULO, sao_paulo_today
from finance.service import SALES_CATEGORY, amount
from registers.models import Partner, PaymentTerm, Product, Store, Warehouse
from sales import charges, models
from stock import service as stock
from stock.service import IN, OUT, Line, source_of

VIEW_ALL = "sales.view_all"
VIEW_COST = "products.view_cost"
# Who sells without connection (the desktop, the mobile): sends offlineAt
OFFLINE = "sales.offline"
# Until the company settings exist (docs/02 §11)
QUOTE_VALIDITY_DAYS = 15
CANCEL_WINDOW_DAYS = 7
MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL = Decimal(10)
EDITABLE = ("draft", "quote", "confirmed")
MONEY = (NOT_NULL, decimal_min("0"), digits(13, 2))
OPTIONAL_MONEY = (decimal_min("0"), digits(13, 2))
PERCENT = (decimal_min("0"), decimal_max("100"), digits(3, 4))
CENT, ZERO2, ZERO4 = Decimal("0.01"), Decimal("0.00"), Decimal("0.0000")


def round2(value) -> Decimal:
    return Decimal(value).quantize(CENT, rounding=ROUND_HALF_UP)


def round4(value) -> Decimal:
    return Decimal(value).quantize(Decimal("0.0001"), rounding=ROUND_HALF_UP)


def dec(value) -> Decimal:
    return value if isinstance(value, Decimal) else Decimal(0)


def lines(order) -> list[Line]:
    """The stock lines of the items"""
    return [Line(row["productId"], dec(row.get("quantity"))) for row in order.children["items"]]


def reserve(tx, order) -> None:
    stock.reserve(tx, order.get("warehouseId"), lines(order))


def release(tx, order) -> None:
    stock.release(tx, order.get("warehouseId"), lines(order))


def charge_of(order) -> charges.Charge:
    return charges.Charge(
        "sales_order",
        order.id,
        "Venda " + (order.get("code") or ""),
        order.get("customerId"),
        order.get("storeId"),
        order.get("issueDate") or sao_paulo_today(),
        order.get("paymentTermId"),
        dec(order.get("total")),
        SALES_CATEGORY,
        order.get("offlineAt"),
    )


def quote_expired(order) -> None:
    valid = order.get("validUntil")
    if valid is not None and order.get("status") == "quote" and valid < sao_paulo_today():
        raise problems.conflict("quote_expired", f"O orçamento venceu em {valid.isoformat()}.")


def complete(tx, order, was_confirmed: bool) -> None:
    """Completes the sale with its payments: the stock goes out at the average cost, and each
    payment becomes a receivable of the sale"""
    quote_expired(order)
    charge = charge_of(order)
    payments = charges.payments_of(order.children["payments"])
    checked = charges.check_payments(tx, charge, payments)
    order.set("changeAmount", checked.change)
    order.set("cashSessionId", checked.session.id if checked.session else None)
    if was_confirmed:
        release(tx, order)
    source = source_of("sale", "sales_order", order.id)
    # A sale made offline (the desktop, docs/12 §4.2) is not refused for the stock: it is checked
    offline = order.get("offlineAt") is not None
    moved = stock.move_lines(tx, order.get("warehouseId"), OUT, source, lines(order), allow_negative=offline)
    if offline:
        order.set("stockReview", below_zero(tx, order.get("warehouseId"), lines(order)))
    total_cost = Decimal(0)
    for i, m in enumerate(moved):
        row = order.children["items"][i]
        if m is not None:
            unit_cost = m.unit_cost
        else:
            found = Product.objects.of(tx.tenant).filter(id=row["productId"]).values_list("average_cost", flat=True)
            unit_cost = amount(found.first())
        total_cost += dec(row.get("quantity")) * unit_cost
        row["unitCost"] = round4(unit_cost)
    order.set("totalCost", round2(total_cost))
    charges.collect(tx, charge, payments, checked)
    # Made offline in a session closed since: it joins it late (docs/13 §3.3)
    late_entry = checked.session is not None and checked.session.status == "closed"
    order.set("lateEntry", late_entry)
    if late_entry:
        from sales import cash

        cash.late(tx, checked.session.id)
    order.set("paidAmount", round2(dec(order.get("total"))))
    order.set("status", "completed")
    order.set("completedAt", tx.now)


def below_zero(tx, warehouse, order_lines: list[Line]) -> bool:
    """The sale left a product of the warehouse with less available than nothing"""
    from django.db.models import F as Column

    from stock.models import StockBalance

    products = [line.product for line in order_lines]
    return (
        StockBalance.objects.of(tx.tenant)
        .filter(warehouse_id=warehouse, product_id__in=products, quantity__lt=Column("reserved_quantity"))
        .exists()
    )


def cancel_completed(tx, order) -> None:
    """Cancels a completed sale within the window: the goods come back at the cost they left
    with, the money paid at once is reversed and the titles are cancelled. A receivable already
    (partly) paid stops it: reverse its settlements first."""
    completed_at = order.get("completedAt")
    if completed_at is not None and completed_at + timedelta(days=CANCEL_WINDOW_DAYS) < timezone.now():
        raise problems.conflict(
            "cancel_window", f"A venda só pode ser cancelada até {CANCEL_WINDOW_DAYS} dias depois de concluída."
        )
    charges.undo(tx, "sales_order", order.id, "Cancelamento da venda " + order.get("code"))
    back = lines(order)
    for i, line in enumerate(back):
        line.unit_cost = order.children["items"][i].get("unitCost")
    stock.move_lines(tx, order.get("warehouseId"), IN, source_of("sale_return", "sales_order", order.id), back)


def percent_of(value: Decimal, percent: Decimal) -> Decimal:
    return round2(value * percent / 100)


def current_price(p: Product) -> Decimal:
    """The promotional price while it runs, else the sale price"""
    now = timezone.now()
    started = p.promo_starts_at is None or p.promo_starts_at <= now
    running = started and (p.promo_ends_at is None or p.promo_ends_at > now)
    if p.promo_price is not None and running:
        return amount(p.promo_price)
    return amount(p.sale_price)


def compute(tx, order) -> None:
    """The totals of a sale (docs/04 §11.1), always by the server: item total = round2(quantity ×
    unit price) − discount (the percent gives the discount); the general discount (percent of the
    items' total, or an amount) is apportioned between the items by their totals, the last taking
    the cents; total = subtotal − discounts + freight + other. Fills the snapshot of each product
    (description, unit, current price)."""
    rows = order.children["items"]
    ids = [row.get("productId") for row in rows if row.get("productId") is not None]
    products = {p.id: p for p in Product.objects.of(tx.tenant).filter(id__in=ids).select_related("unit")}
    subtotal = items_discount = items_total = Decimal(0)
    for i, row in enumerate(rows):
        field = f"items[{i}]"
        p = products.get(row.get("productId"))
        if p is None:
            raise problems.invalid(field + ".productId", "Produto não encontrado.")
        if not p.active:
            raise problems.invalid(field + ".productId", p.sku + " está inativo.")
        quantity = dec(row.get("quantity"))
        if not p.allow_fraction and quantity != quantity.to_integral_value(ROUND_DOWN):
            raise problems.invalid(field + ".quantity", p.sku + " não é vendido fracionado.")
        row["line"] = i + 1
        description = row.get("description")
        row["description"] = description.strip() if isinstance(description, str) and description.strip() else p.name
        row["unitCode"] = p.unit.code if p.unit_id else None
        price = row.get("unitPrice")
        price = round2(price if isinstance(price, Decimal) else current_price(p))
        row["unitPrice"] = price
        gross = round2(quantity * price)
        percent = dec(row.get("discountPercent"))
        if percent > 0:
            discount = percent_of(gross, percent)
        else:
            row["discountPercent"] = ZERO4
            discount = round2(dec(row.get("discountAmount")))
        row["discountAmount"] = discount
        if discount > gross:
            raise problems.invalid(field + ".discountAmount", "O desconto não pode ser maior que o valor do item.")
        row["total"] = round2(gross - discount)
        subtotal += gross
        items_discount += discount
        items_total += gross - discount
    percent = dec(order.get("discountPercent"))
    if percent > 0:
        general = percent_of(items_total, percent)
    else:
        order.set("discountPercent", ZERO4)
        general = round2(dec(order.get("generalDiscountAmount")))
    order.set("generalDiscountAmount", general)
    if general > items_total:
        raise problems.invalid("generalDiscountAmount", "O desconto não pode ser maior que os itens.")
    # The general discount by the totals of the items; the last one takes the cents
    given = Decimal(0)
    for i, row in enumerate(rows):
        if i == len(rows) - 1:
            share = general - given
        elif items_total == 0:
            share = Decimal(0)
        else:
            share = round2(general * row["total"] / items_total)
        given += share
        row["apportionedDiscount"] = round2(share)
    discount = items_discount + general
    order.set("subtotal", round2(subtotal))
    order.set("discountAmount", round2(discount))
    order.set("total", round2(subtotal - discount + dec(order.get("freightAmount")) + dec(order.get("otherAmount"))))


def approve_discount(caller, order) -> None:
    """A discount above the limit needs sales.discount_override (docs/04 §11.1); who grants it is
    recorded"""
    subtotal = dec(order.get("subtotal"))
    percent = Decimal(0)
    if subtotal:
        ratio = dec(order.get("discountAmount")) * 100 / subtotal
        percent = ratio.quantize(Decimal("0.0001"), rounding=ROUND_HALF_EVEN)
    if percent <= MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL:
        order.set("approvedDiscountBy", None)
        return
    if not caller.can("sales.discount_override"):
        raise problems.forbidden(
            "discount_requires_approval",
            f"Desconto acima de {MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL}% exige aprovação.",
        )
    order.set("approvedDiscountBy", caller.user_id)


def hide_cost(view: dict) -> None:
    view["totalCost"] = None
    for item in view.get("items", []):
        item["unitCost"] = None


class OrderHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """On every create and edit, in its transaction. The body never sets what the API
        decides: the status (only the actions move it), the seller (the caller, unless they have
        sales.view_all), the stamps of the actions, the paid and cost amounts. It fills the
        defaults, checks the references, computes the totals and checks the discount. On a
        confirmed sale the reservation follows the new items."""
        view_all = caller.can(VIEW_ALL)
        # The number is taken last, right before the stock and the money: its sequence stays
        # locked until the commit, so the other sales of the company wait for this one
        numbering = existing is None and record.get("number") is None
        if existing is not None:
            documents.require_editable(existing, *EDITABLE)
            record.set("status", existing.get("status"))
            record.set("offlineAt", existing.get("offlineAt"))
            if not view_all or record.get("sellerId") is None:
                record.set("sellerId", existing.get("sellerId"))
        elif numbering:
            offline_at = record.get("offlineAt")
            if offline_at is not None:
                # Sold without connection: who may (docs/13 §1)
                caller.require(OFFLINE)
                # A clock ahead of the server's is taken as now
                if offline_at > tx.now:
                    offline_at = tx.now
                    record.set("offlineAt", offline_at)
                record.set("issueDate", offline_at.astimezone(SAO_PAULO).date())
            if record.get("status") != "quote":
                record.set("status", "draft")
            # Only who sees every sale sells in another's name
            if record.get("sellerId") is None or not view_all:
                record.set("sellerId", caller.user_id)
            for name in ("cashSessionId", "serviceOrderId", "approvedDiscountBy", "confirmedAt"):
                record.set(name, None)
        for name in ("completedAt", "cancelledAt", "cancelReason"):
            record.set(name, None)
        record.set("stockReview", existing.get("stockReview") if existing is not None else False)
        record.set("lateEntry", existing.get("lateEntry") if existing is not None else False)
        for name in ("paidAmount", "changeAmount", "totalCost"):
            record.set(name, ZERO2)
        for row in record.children["items"]:
            row["unitCost"] = ZERO4
        self.check_references(tx, record)
        issue = record.get("issueDate")
        if issue is not None and record.get("status") == "quote" and record.get("validUntil") is None:
            record.set("validUntil", issue + timedelta(days=QUOTE_VALIDITY_DAYS))
        compute(tx, record)
        approve_discount(caller, record)
        # A confirmed sale moves its reservation to the new items
        if existing is not None and existing.get("status") == "confirmed":
            release(tx, existing)
            reserve(tx, record)
        if numbering:
            documents.number(tx, record, "sales_order")
        # POST with "complete": true (POS, mobile)
        if existing is None and record.body.get("complete") is True and record.get("status") != "completed":
            caller.require("sales.complete")
            if record.id is None:
                record.id = new_id()
            complete(tx, record, False)

    @staticmethod
    def check_references(tx, record) -> None:
        """The store, its warehouse (the default one when not given), the customer (whose name
        and document fill the blanks) and the payment term"""
        store = record.get("storeId")
        if not Store.objects.of(tx.tenant).filter(id=store).exists():
            raise problems.invalid("storeId", "Loja não encontrada.")
        warehouses = Warehouse.objects.of(tx.tenant)
        if record.get("warehouseId") is None:
            default = warehouses.filter(store_id=store, is_default=True).order_by("id").values_list("id", flat=True)
            found = default.first()
            if found is None:
                raise problems.invalid("warehouseId", "A loja não tem depósito padrão.")
            record.set("warehouseId", found)
        stock.require_warehouse(tx, record.get("warehouseId"), "warehouseId")
        warehouse = warehouses.get(id=record.get("warehouseId"))
        if warehouse.store_id != store:
            raise problems.invalid("warehouseId", "O depósito deve ser da loja da venda.")
        if not warehouse.allow_sale:
            raise problems.invalid("warehouseId", "O depósito não permite venda.")
        customer = record.get("customerId")
        if customer is not None:
            partner = Partner.objects.of(tx.tenant).filter(id=customer).first()
            if partner is None or not partner.is_customer or not partner.active:
                raise problems.invalid("customerId", "O parceiro não é um cliente ativo.")
            name = record.get("customerName")
            if not isinstance(name, str) or not name.strip():
                record.set("customerName", partner.name)
            if record.get("customerDocument") is None and partner.document:
                record.set("customerDocument", partner.document)
        term = record.get("paymentTermId")
        if term is not None and not PaymentTerm.objects.of(tx.tenant).filter(id=term).exists():
            raise problems.invalid("paymentTermId", "Condição de pagamento não encontrada.")

    def before_delete(self, tx, record):
        documents.require_editable(record, *EDITABLE)
        if record.get("status") == "confirmed":
            release(tx, record)

    def present(self, caller, record, view):
        """Costs need products.view_cost"""
        if not caller.can(VIEW_COST):
            hide_cost(view)

    def owner(self, caller):
        return None if caller.can(VIEW_ALL) else ["sellerId"]

    def filter(self, origin, queryset, tenant):
        start, end = date_param(origin, "dateFrom"), date_param(origin, "dateTo")
        if start is not None:
            queryset = queryset.filter(issue_date__gte=start)
        if end is not None:
            queryset = queryset.filter(issue_date__lte=end)
        return queryset


ORDER = Spec(
    entity="SalesOrder",
    model=models.SalesOrder,
    permission="sales",
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # PV-000001
        F("code").in_(Mode.READ_ONLY),
        F("channel").with_(NOT_NULL, pattern("|".join(models.CHANNELS))).or_("counter"),
        # On create draft (default) or quote; afterwards changed by the actions only
        F("status").with_(pattern("|".join(models.STATUSES))).or_("draft"),
        # null: the final consumer
        F("customerId", Kind.UUID, attr="customer_id"),
        F("customerName").with_(max_len(255)),
        F("customerDocument").with_(pattern("[0-9]{11}|[0-9]{14}", "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.")),
        F("storeId", Kind.UUID, attr="store_id").with_(NOT_NULL),
        # The default warehouse of the store when not given
        F("warehouseId", Kind.UUID, attr="warehouse_id"),
        # The user who creates it when not given
        F("sellerId", Kind.UUID, attr="seller_id"),
        F("cashSessionId", Kind.UUID, attr="cash_session_id").in_(Mode.READ_ONLY),
        # When the sale comes from a service order
        F("serviceOrderId", Kind.UUID).in_(Mode.READ_ONLY),
        F("issueDate", Kind.DATE).today(),
        # Of a quote: 15 days after it when not given
        F("validUntil", Kind.DATE),
        F("deliveryDate", Kind.DATE),
        F("paymentTermId", Kind.UUID, attr="payment_term_id"),
        # Σ round2(quantity × unitPrice)
        Dec("subtotal", 2).in_(Mode.READ_ONLY).value("0.00"),
        # General discount in percent of the items' total; gives generalDiscountAmount when set
        Dec("discountPercent", 4).with_(*PERCENT).value("0.0000"),
        # General discount (beyond the items'), apportioned between them
        Dec("generalDiscountAmount", 2).with_(*OPTIONAL_MONEY).value("0.00"),
        # Σ discount of the items + general discount
        Dec("discountAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("freightAmount", 2).with_(*MONEY).or_("0.00"),
        Dec("otherAmount", 2).with_(*MONEY).or_("0.00"),
        # subtotal − discountAmount + freightAmount + otherAmount
        Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
        # Σ quantity × unitCost, for the margin; null in the answer without products.view_cost
        Dec("totalCost", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("paidAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("changeAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        F("shippingAddress", Kind.JSON),
        # Printed on the document
        F("notes").with_(max_len(5000)),
        F("internalNotes").with_(max_len(5000)),
        F("approvedDiscountBy", Kind.UUID).in_(Mode.READ_ONLY),
        F("confirmedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("completedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelledAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelReason").in_(Mode.READ_ONLY),
        # When it was made at a counter without connection (the desktop, docs/12 §4.2): taken on
        # create only, it gives the issueDate, and the stock may go below zero
        F("offlineAt", Kind.INSTANT),
        # A sale made offline that took more stock than there was: to be checked
        F("stockReview", Kind.BOOL).in_(Mode.READ_ONLY).value(False),
        # A sale made offline that joined its cash session after the closing (docs/13 §3.3)
        F("lateEntry", Kind.BOOL).in_(Mode.READ_ONLY).value(False),
    ],
    # On create, "complete": true (write only) completes the sale with its payments
    children=[
        Child(
            "items",
            models.SalesOrderItem,
            "sales_order",
            [
                F("line", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                # Snapshot of the product name when blank
                F("description").with_(max_len(255)),
                F("unitCode").in_(Mode.READ_ONLY),
                Dec("quantity", 4).with_(NOT_NULL, decimal_min("0", False), digits(11, 4)),
                # The current price of the product (the promotion while it runs) when not given
                Dec("unitPrice", 2).with_(*OPTIONAL_MONEY),
                # Gives discountAmount when set
                Dec("discountPercent", 4).with_(*PERCENT).value("0.0000"),
                Dec("discountAmount", 2).with_(*OPTIONAL_MONEY).value("0.00"),
                # Share of the general discount of the order (docs/04 §11.1)
                Dec("apportionedDiscount", 2).in_(Mode.READ_ONLY).value("0.00"),
                # round2(quantity × unitPrice) − discountAmount
                Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
                # Average cost when the sale was completed
                Dec("unitCost", 4).in_(Mode.READ_ONLY).value("0.0000"),
                Dec("commissionPercent", 4).with_(*PERCENT).or_("0.0000"),
                F("notes").with_(max_len(5000)),
            ],
            order=("line", "id"),
            rules=(NOT_EMPTY, max_len(500)),
        ),
        Child(
            "payments",
            models.SalesOrderPayment,
            "sales_order",
            [
                F("paymentMethodId", Kind.UUID, attr="payment_method_id").with_(NOT_NULL),
                Dec("amount", 2).with_(NOT_NULL, decimal_min("0", False), digits(13, 2)),
                F("installments", Kind.SMALLINT).with_(NOT_NULL, minimum(1), maximum(48)).value(1),
                # Cash handed over: the change is receivedAmount - amount
                Dec("receivedAmount", 2).with_(*OPTIONAL_MONEY),
                F("authorizationCode").with_(max_len(60)),
                F("cardBrand").with_(max_len(30)),
                F("pixTxid").with_(max_len(100)),
                # First due date of a receivable (store credit, bank slip); 30 days after the
                # sale when not given
                F("firstDueDate", Kind.DATE),
                F("notes").with_(max_len(1000)),
            ],
            rules=(max_len(20),),
        ),
    ],
    search=["code", "customerName", "customerDocument"],
    extra=["dateFrom", "dateTo"],
    hooks=OrderHooks(),
    # The desktop sends the sales it made offline again until it gets an answer
    client_ids=True,
)

PAYMENTS = ORDER.children[1]
