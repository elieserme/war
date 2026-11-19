"""
The purchases (docs/04 §7, §11.1, §11.5), as the Go API's purchases/purchases.go: orders to
suppliers and receipts of goods. The totals are always computed by the server: item total =
round2(quantity × unitCost) − discount; document total = subtotal − discounts + freight + other
costs. Confirming a receipt moves the stock in at the cost of each item with its share of freight
and other costs, updates the product costs (and the sale price when asked), the received
quantities of the order and makes the payable.
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal

from django.urls import path

from core import access, documents, problems, resources
from core.hooks import NoHooks
from core.http import body_of, created, origin_of, required
from core.ids import new_id
from core.resources import View, routes
from core.spec import (
    NOT_BLANK,
    NOT_EMPTY,
    NOT_NULL,
    Child,
    Dec,
    Errors,
    F,
    Kind,
    Mode,
    Spec,
    Transform,
    check,
    decimal_min,
    digits,
    max_len,
    pattern,
    typed,
)
from finance import service as finance
from finance.models import FinancialCategory, FinancialTitle
from finance.titles import TITLE
from purchases import models
from registers.models import Partner, PaymentTerm, Product, Store, Warehouse
from stock import service as stock
from stock.service import IN, OUT, Line, source_of

MONEY = (NOT_NULL, decimal_min("0"), digits(13, 2))
QUANTITY = (NOT_NULL, decimal_min("0", False), digits(11, 4))
COST = (NOT_NULL, decimal_min("0"), digits(11, 4))
ZERO2, ZERO4 = Decimal("0.00"), Decimal("0.0000")


def round_to(value, places: int) -> Decimal:
    return Decimal(value).quantize(Decimal(1).scaleb(-places), rounding=ROUND_HALF_UP)


def dec(value) -> Decimal:
    return value if isinstance(value, Decimal) else Decimal(0)


def require_supplier(tx, id_) -> None:
    found = Partner.objects.of(tx.tenant).filter(id=id_).first() if id_ is not None else None
    if found is None:
        raise problems.invalid("supplierId", "Fornecedor não encontrado.")
    if not found.is_supplier or not found.active:
        raise problems.invalid("supplierId", "O parceiro não é um fornecedor ativo.")


def product_names(tx, record) -> dict:
    ids = [row.get("productId") for row in record.children["items"] if row.get("productId")]
    return dict(Product.objects.of(tx.tenant).filter(id__in=ids).values_list("id", "name"))


def product_name(names: dict, id_, index: int) -> str:
    name = names.get(id_)
    if name is None:
        raise problems.invalid(f"items[{index}].productId", "Produto não encontrado.")
    return name


def require_term(tx, id_) -> None:
    if id_ is not None and not PaymentTerm.objects.of(tx.tenant).filter(id=id_).exists():
        raise problems.invalid("paymentTermId", "Condição de pagamento não encontrada.")


def gross(quantity: Decimal, unit_cost: Decimal) -> Decimal:
    return round_to(quantity * unit_cost, 2)


def totals(record) -> None:
    """The item totals of the document, and its subtotal, discount and total"""
    subtotal = discount = Decimal(0)
    for i, row in enumerate(record.children["items"]):
        quantity, cost, item_discount = (
            dec(row.get("quantity")),
            dec(row.get("unitCost")),
            dec(row.get("discountAmount")),
        )
        value = gross(quantity, cost)
        if item_discount > value:
            raise problems.invalid(f"items[{i}].discountAmount", "O desconto não pode ser maior que o valor do item.")
        row["total"] = round_to(value - item_discount, 2)
        subtotal += value
        discount += item_discount
    total = subtotal - discount + dec(record.get("freightAmount")) + dec(record.get("otherCosts"))
    record.set("subtotal", round_to(subtotal, 2))
    record.set("discountAmount", round_to(discount, 2))
    record.set("total", round_to(total, 2))


def apportion(value: Decimal, item_totals: list[Decimal], quantities: list[Decimal]) -> list[Decimal]:
    """Splits value between the items in proportion to their totals (by quantity when every total
    is zero); the last item gets the cents left by the rounding"""
    weights = item_totals if sum(item_totals, Decimal(0)) > 0 else quantities
    base = sum(weights, Decimal(0))
    given = Decimal(0)
    shares = []
    for i, weight in enumerate(weights):
        if i == len(weights) - 1:
            share = value - given
        elif base == 0:
            share = ZERO2
        else:
            share = round_to(value * weight / base, 2)
        given += share
        shares.append(share)
    return shares


def receipt_totals(receipt) -> None:
    """The totals of a receipt, with the share of freight and other costs of each item"""
    totals(receipt)
    costs = dec(receipt.get("freightAmount")) + dec(receipt.get("otherCosts"))
    rows = receipt.children["items"]
    shares = apportion(costs, [dec(r.get("total")) for r in rows], [dec(r.get("quantity")) for r in rows])
    for row, share in zip(rows, shares, strict=True):
        row["apportionedCosts"] = round_to(share, 2)


def entry_cost(total: Decimal, apportioned: Decimal, quantity: Decimal) -> Decimal:
    """The cost of each unit received: (item total + its share of freight and other costs) /
    quantity"""
    return round_to((total + apportioned) / quantity, 4)


def keep_document(tx, record, existing, key: str, *nulls: str) -> None:
    """What the document keeps on a create (number, status) or from the stored one"""
    if existing is not None:
        documents.require_editable(existing, "draft")
        return
    if documents.number(tx, record, key):
        record.set("status", "draft")
        for name in nulls:
            record.set(name, None)


def blank(value) -> bool:
    return not isinstance(value, str) or not value.strip()


class OrderHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        keep_document(tx, record, existing, "purchase_order", "sentAt", "cancelledAt", "cancelReason")
        require_supplier(tx, record.get("supplierId"))
        store = record.get("storeId")
        if not Store.objects.of(tx.tenant).filter(id=store).exists():
            raise problems.invalid("storeId", "Loja não encontrada.")
        warehouses = Warehouse.objects.of(tx.tenant)
        if record.get("warehouseId") is None:
            found = warehouses.filter(store_id=store, is_default=True).order_by("id").values_list("id", flat=True)
            default = found.first()
            if default is None:
                raise problems.invalid("warehouseId", "A loja não tem depósito padrão.")
            record.set("warehouseId", default)
        stock.require_warehouse(tx, record.get("warehouseId"), "warehouseId")
        if not warehouses.filter(id=record.get("warehouseId"), store_id=store).exists():
            raise problems.invalid("warehouseId", "O depósito deve ser da loja do pedido.")
        require_term(tx, record.get("paymentTermId"))
        expected, issue = record.get("expectedDate"), record.get("issueDate")
        if expected is not None and issue is not None and expected < issue:
            raise problems.invalid("expectedDate", "A previsão deve ser depois da emissão.")
        names = product_names(tx, record)
        for i, row in enumerate(record.children["items"]):
            name = product_name(names, row.get("productId"), i)
            row["line"] = i + 1
            if blank(row.get("description")):
                row["description"] = name
            row["receivedQuantity"] = ZERO4
        totals(record)

    def before_delete(self, tx, record):
        documents.require_editable(record, "draft")


ORDER = Spec(
    entity="PurchaseOrder",
    model=models.PurchaseOrder,
    permission="purchase_orders",
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # PC-000001
        F("code").in_(Mode.READ_ONLY),
        F("supplierId", Kind.UUID, attr="supplier_id").with_(NOT_NULL),
        F("storeId", Kind.UUID, attr="store_id").with_(NOT_NULL),
        # Where the goods go; the default warehouse of the store when not given
        F("warehouseId", Kind.UUID, attr="warehouse_id"),
        # draft, sent, partially_received, received or cancelled
        F("status").in_(Mode.READ_ONLY).of(*models.ORDER_STATUSES).or_("draft"),
        F("issueDate", Kind.DATE).today(),
        F("expectedDate", Kind.DATE),
        F("paymentTermId", Kind.UUID, attr="payment_term_id"),
        # Σ round2(quantity × unitCost)
        Dec("subtotal", 2).in_(Mode.READ_ONLY).value("0.00"),
        # Σ discount of the items
        Dec("discountAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("freightAmount", 2).with_(*MONEY).or_("0.00"),
        Dec("otherCosts", 2).with_(*MONEY).or_("0.00"),
        # subtotal − discountAmount + freightAmount + otherCosts
        Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
        F("notes").with_(max_len(5000)),
        F("internalNotes").with_(max_len(5000)),
        F("sentAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelledAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("cancelReason").in_(Mode.READ_ONLY),
    ],
    children=[
        Child(
            "items",
            models.PurchaseOrderItem,
            "purchase_order",
            [
                # 1, 2, ...: the position in the order
                F("line", Kind.SMALLINT).in_(Mode.READ_ONLY).value(0),
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                # Snapshot of the product name when blank
                F("description").with_(max_len(255)),
                F("supplierSku").with_(max_len(60)),
                Dec("quantity", 4).with_(*QUANTITY),
                # Accumulated by the confirmed receipts
                Dec("receivedQuantity", 4).in_(Mode.READ_ONLY).value("0.0000"),
                Dec("unitCost", 4).with_(*COST),
                Dec("discountAmount", 2).with_(*MONEY).or_("0.00"),
                # round2(quantity × unitCost) − discountAmount
                Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
            ],
            order=("line", "id"),
            rules=(NOT_EMPTY, max_len(500)),
        )
    ],
    search=["code", "notes"],
    hooks=OrderHooks(),
)


class ReceiptHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        keep_document(tx, record, existing, "purchase_receipt", "receivedAt")
        supplier = record.get("supplierId")
        require_supplier(tx, supplier)
        stock.require_warehouse(tx, record.get("warehouseId"), "warehouseId")
        require_term(tx, record.get("paymentTermId"))
        category = record.get("financialCategoryId")
        if category is not None:
            kind = FinancialCategory.objects.of(tx.tenant).filter(id=category).values_list("kind", flat=True).first()
            if kind != "expense":
                raise problems.invalid("financialCategoryId", "Informe uma categoria de despesa.")
        order = None
        if record.get("purchaseOrderId") is not None:
            order = resources.find(ORDER, tx.tenant, record.get("purchaseOrderId"))
            if order is None:
                raise problems.invalid("purchaseOrderId", "Pedido de compra não encontrado.")
            if order.get("supplierId") != supplier:
                raise problems.invalid("supplierId", "O fornecedor deve ser o do pedido.")
        names = product_names(tx, record)
        for i, row in enumerate(record.children["items"]):
            product = row.get("productId")
            name = product_name(names, product, i)
            if blank(row.get("description")):
                row["description"] = name
            item = row.get("purchaseOrderItemId")
            if item is not None:
                rows = order.children["items"] if order else []
                if not any(each.get("id") == item and each.get("productId") == product for each in rows):
                    raise problems.invalid(
                        f"items[{i}].purchaseOrderItemId", "Item do pedido não encontrado para este produto."
                    )
            if row.get("updateSalePrice") and row.get("newSalePrice") is None:
                raise problems.invalid(f"items[{i}].newSalePrice", "Informe o novo preço de venda.")
        receipt_totals(record)

    def before_delete(self, tx, record):
        documents.require_editable(record, "draft")


RECEIPT = Spec(
    entity="PurchaseReceipt",
    model=models.PurchaseReceipt,
    permission="purchase_receipts",
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # REC-000001
        F("code").in_(Mode.READ_ONLY),
        # null: a receipt without an order
        F("purchaseOrderId", Kind.UUID, attr="purchase_order_id"),
        F("supplierId", Kind.UUID, attr="supplier_id").with_(NOT_NULL),
        F("warehouseId", Kind.UUID, attr="warehouse_id").with_(NOT_NULL),
        # draft, confirmed or cancelled
        F("status").in_(Mode.READ_ONLY).of(*models.RECEIPT_STATUSES).or_("draft"),
        # Invoice (NF-e) of the supplier
        F("invoiceNumber").with_(max_len(20)),
        F("invoiceSeries").with_(max_len(5)),
        F("invoiceKey").with_(pattern("[0-9]{44}", "A chave de acesso tem 44 dígitos.")).as_(Transform.DIGITS),
        F("invoiceDate", Kind.DATE),
        F("receivedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        Dec("subtotal", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("discountAmount", 2).in_(Mode.READ_ONLY).value("0.00"),
        Dec("freightAmount", 2).with_(*MONEY).or_("0.00"),
        Dec("otherCosts", 2).with_(*MONEY).or_("0.00"),
        Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
        # On confirm, a payable title with the installments of paymentTermId
        F("generatePayable", Kind.BOOL).with_(NOT_NULL).or_(True),
        F("paymentTermId", Kind.UUID, attr="payment_term_id"),
        # Category of the payable; "Compras de mercadorias" when not given
        F("financialCategoryId", Kind.UUID, attr="financial_category_id"),
        F("notes").with_(max_len(5000)),
    ],
    children=[
        Child(
            "items",
            models.PurchaseReceiptItem,
            "receipt",
            [
                # The item of the order it receives, when the receipt is of an order
                F("purchaseOrderItemId", Kind.UUID, attr="purchase_order_item_id"),
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                # Snapshot of the product name when blank
                F("description").with_(max_len(255)),
                Dec("quantity", 4).with_(*QUANTITY),
                Dec("unitCost", 4).with_(*COST),
                Dec("discountAmount", 2).with_(*MONEY).or_("0.00"),
                # Share of the freight and other costs, by the value of the item
                Dec("apportionedCosts", 2).in_(Mode.READ_ONLY).value("0.00"),
                Dec("total", 2).in_(Mode.READ_ONLY).value("0.00"),
                # On confirm, the product gets newSalePrice
                F("updateSalePrice", Kind.BOOL).with_(NOT_NULL).or_(False),
                Dec("newSalePrice", 2).with_(decimal_min("0"), digits(13, 2)),
            ],
            rules=(NOT_EMPTY, max_len(500)),
        )
    ],
    search=["code", "invoiceNumber", "invoiceKey"],
    hooks=ReceiptHooks(),
)


def action_view(spec: Spec, permission: str, body):
    class ActionView(View):
        def post(self, request, id):
            return documents.run(request, id, spec, permission, body)

    return ActionView.as_view()


def send(a: documents.Action) -> None:
    """draft → sent"""
    if a.status != "draft":
        raise documents.invalid_status(a.status, "enviar")
    a.record.set("status", "sent")
    a.record.set("sentAt", a.tx.now)


class CancelOrder(View):
    """Only without confirmed receipts; its draft receipts can no longer be confirmed"""

    def post(self, request, id):
        access.authenticate(request)
        body = required(body_of(request), "cancel")
        reason = typed(body, "reason", Kind.TEXT)
        errs = Errors()
        check(errs, "reason", reason, [NOT_BLANK, max_len(1000)])
        errs.check()

        def cancel(a: documents.Action) -> None:
            if a.status not in ("draft", "sent"):
                raise documents.invalid_status(a.status, "cancelar")
            a.record.set("status", "cancelled")
            a.record.set("cancelledAt", a.tx.now)
            a.record.set("cancelReason", reason.strip())

        return documents.run(request, id, ORDER, "purchase_orders.approve", cancel)


class Receive(View):
    """A draft receipt of what is still to be received, in the order's warehouse; the freight and
    other costs of the order come with the first receipt"""

    def post(self, request, id):
        made = {}

        def receive(a: documents.Action) -> None:
            if a.status not in ("sent", "partially_received"):
                raise documents.invalid_status(a.status, "receber")
            order, tx = a.record, a.tx
            confirmed = models.PurchaseReceipt.objects.of(tx.tenant).filter(
                purchase_order_id=order.id, status="confirmed"
            )
            first = not confirmed.exists()
            receipt = RECEIPT.empty()
            receipt.id = new_id()
            documents.number(tx, receipt, "purchase_receipt")
            receipt.set("purchaseOrderId", order.id)
            for name in ("supplierId", "warehouseId", "paymentTermId"):
                receipt.set(name, order.get(name))
            for name in ("freightAmount", "otherCosts"):
                receipt.set(name, dec(order.get(name)) if first else ZERO2)
            for item in order.children["items"]:
                quantity = dec(item.get("quantity"))
                left = quantity - dec(item.get("receivedQuantity"))
                if left <= 0:
                    continue
                row = RECEIPT.children[0].row()
                row["id"] = new_id()
                row["purchaseOrderItemId"] = item.get("id")
                for name in ("productId", "description", "unitCost"):
                    row[name] = item.get(name)
                row["quantity"] = round_to(left, 4)
                # The discount of the order item, in proportion to what is left
                row["discountAmount"] = round_to(dec(item.get("discountAmount")) * left / quantity, 2)
                receipt.children["items"].append(row)
            receipt_totals(receipt)
            resources.insert(tx, receipt)
            made["id"] = receipt.id
            made["caller"] = a.caller

        documents.run(request, id, ORDER, "purchase_receipts.create", receive)
        view = resources.answer(made["caller"], RECEIPT, made["id"])
        return created(view, origin_of(request).base + "/v1/purchase-receipts/" + str(made["id"]))


def lock_order(tx, receipt):
    """The order of the receipt, locked: as stored and a copy to change; (None, None) without one"""
    id_ = receipt.get("purchaseOrderId")
    order = resources.find(ORDER, tx.tenant, id_, lock=True) if id_ is not None else None
    return (order, order.clone()) if order is not None else (None, None)


def receive_quantities(order, receipt, sign: int) -> None:
    """Adds (sign 1) or takes back (sign -1) the received quantities of the order and updates its
    status"""
    items = {row.get("id"): row for row in order.children["items"]}
    for i, row in enumerate(receipt.children["items"]):
        item = items.get(row.get("purchaseOrderItemId")) if row.get("purchaseOrderItemId") else None
        if item is None:
            continue
        quantity, received = dec(item.get("quantity")), dec(item.get("receivedQuantity"))
        following = received + dec(row.get("quantity")) * sign
        if following > quantity:
            left = finance.plain(quantity - received)
            raise problems.invalid(f"items[{i}].quantity", f"Recebimento maior que o saldo do pedido ({left}).")
        item["receivedQuantity"] = round_to(max(following, Decimal(0)), 4)
    rows = order.children["items"]
    if all(dec(r.get("receivedQuantity")) >= dec(r.get("quantity")) for r in rows):
        order.set("status", "received")
    elif any(dec(r.get("receivedQuantity")) > 0 for r in rows):
        order.set("status", "partially_received")
    else:
        order.set("status", "sent")


def confirm(a: documents.Action) -> None:
    """Moves the stock in, the costs and the order: draft → confirmed"""
    from registers.products import PRODUCT

    if a.status != "draft":
        raise documents.invalid_status(a.status, "confirmar")
    receipt, tx = a.record, a.tx
    stored, changed = lock_order(tx, receipt)
    if stored is not None and stored.get("status") not in ("sent", "partially_received"):
        raise problems.conflict(
            "invalid_status",
            f"O pedido {stored.get('code')} está em {stored.get('status')} e não pode ser recebido.",
        )
    stock.require_warehouse(tx, receipt.get("warehouseId"), "warehouseId")
    receipt_totals(receipt)
    if stored is not None:
        receive_quantities(changed, receipt, 1)
        resources.write(tx, stored, changed)
    lines = []
    for row in receipt.children["items"]:
        quantity = dec(row.get("quantity"))
        cost = entry_cost(dec(row.get("total")), dec(row.get("apportionedCosts")), quantity)
        product = row.get("productId")
        lines.append(Line(product, quantity, cost))
        existing = resources.find(PRODUCT, tx.tenant, product, lock=True)
        if existing is not None:
            updated = existing.clone()
            updated.set("costPrice", cost)
            if row.get("updateSalePrice"):
                updated.set("salePrice", row.get("newSalePrice"))
            resources.write(tx, existing, updated)
    source = source_of("purchase", "purchase_receipt", receipt.id)
    stock.move_lines(tx, receipt.get("warehouseId"), IN, source, lines)
    if receipt.get("generatePayable"):
        payable(tx, receipt)
    receipt.set("status", "confirmed")
    receipt.set("receivedAt", tx.now)


def payable(tx, receipt) -> None:
    """The payable of the receipt (docs/04 §11.5): installments by the term from the invoice date
    (or today), in the category given or "Compras de mercadorias" """
    category = receipt.get("financialCategoryId") or finance.category_by_code(tx, finance.PURCHASES_CATEGORY)
    if category is None:
        raise problems.invalid("financialCategoryId", "Informe a categoria da conta a pagar.")
    total = dec(receipt.get("total"))
    if total <= 0:
        return
    from core.text import sao_paulo_today

    start = receipt.get("invoiceDate") or sao_paulo_today()
    dues = [finance.Due(start, total)]
    term = receipt.get("paymentTermId")
    if term is not None:
        installments, found = finance.term_installments(tx, term)
        if found:
            dues = finance.split(total, installments, start)
    code = receipt.get("code")
    invoice = receipt.get("invoiceNumber")
    description = f"Compra {code} (NF {invoice})" if invoice is not None else "Compra " + code
    store = Warehouse.objects.of(tx.tenant).filter(id=receipt.get("warehouseId")).values_list("store_id", flat=True)
    title = finance.NewTitle(
        "payable",
        receipt.get("supplierId"),
        description,
        category,
        store.first(),
        "purchase_receipt",
        receipt.id,
        dues,
        None,
        invoice,
    )
    finance.create_title(tx, title)


def cancel_receipt(a: documents.Action) -> None:
    """A confirmed receipt takes its goods back out (409 insufficient_stock when they were used)
    and its payable, unless something was paid (reverse it first)"""
    receipt, tx = a.record, a.tx
    if a.status == "confirmed":
        stored, changed = lock_order(tx, receipt)
        if stored is not None:
            receive_quantities(changed, receipt, -1)
            resources.write(tx, stored, changed)
        notes = "Cancelamento de " + receipt.get("code")
        # Exits take the current average cost (docs/04 §11.2)
        lines = [Line(row.get("productId"), dec(row.get("quantity")), None, notes) for row in receipt.children["items"]]
        source = source_of("reversal", "purchase_receipt", receipt.id)
        stock.move_lines(tx, receipt.get("warehouseId"), OUT, source, lines)
        titles = FinancialTitle.objects.of(tx.tenant).filter(source_type="purchase_receipt", source_id=receipt.id)
        for id_ in titles.order_by("id").values_list("id", flat=True):
            title = resources.find(TITLE, tx.tenant, id_, lock=True)
            updated = title.clone()
            finance.cancel(updated, notes, tx.now)
            resources.write(tx, title, updated)
    elif a.status != "draft":
        raise documents.invalid_status(a.status, "cancelar")
    receipt.set("status", "cancelled")


urlpatterns = [
    path("v1/purchase-orders/<str:id>/send", action_view(ORDER, "purchase_orders.approve", send)),
    path("v1/purchase-orders/<str:id>/cancel", CancelOrder.as_view()),
    path("v1/purchase-orders/<str:id>/receive", Receive.as_view()),
    *routes("purchase-orders", ORDER),
    path("v1/purchase-receipts/<str:id>/confirm", action_view(RECEIPT, "purchase_receipts.confirm", confirm)),
    path("v1/purchase-receipts/<str:id>/cancel", action_view(RECEIPT, "purchase_receipts.confirm", cancel_receipt)),
    *routes("purchase-receipts", RECEIPT),
]
