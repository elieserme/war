"""
Transfers between warehouses and inventory counts (docs/04 §6, §11.2), as the Go API's
stock/documents.go: documents with a number and a status, each guarded by one permission for
every action (stock.transfer, stock.inventory).
"""

from django.urls import path

from core import access, documents, problems
from core.hooks import NoHooks
from core.http import body_of, required
from core.ids import new_id
from core.json import scaled
from core.resources import View, routes
from core.spec import (
    NOT_EMPTY,
    NOT_NULL,
    Child,
    Dec,
    Errors,
    F,
    Kind,
    Mode,
    Spec,
    check,
    decimal_min,
    digits,
    items_of,
    max_len,
    pattern,
    typed,
)
from registers.catalog import subtree
from registers.models import Product, ProductCategory
from stock import models, service
from stock.service import IN, OUT, Line, source_of

TRANSFER_GUARD = "stock.transfer"
INVENTORY_GUARD = "stock.inventory"


def check_items(tx, record, document: str) -> None:
    """422 unless the product of each item is stocked and not repeated"""
    ids = [row.get("productId") for row in record.children.get("items", [])]
    known = service.products(tx, [i for i in ids if i is not None])
    seen = set()
    for i, id_ in enumerate(ids):
        field = f"items[{i}].productId"
        info = known.get(id_)
        if info is None:
            raise problems.invalid(field, "Produto não encontrado.")
        if not info.controls_stock:
            raise problems.invalid(field, info.sku + " não controla estoque.")
        if id_ in seen:
            raise problems.invalid(field, f"Produto repetido na {document}.")
        seen.add(id_)


class TransferHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if existing is not None:
            documents.require_editable(existing, "draft")
        elif documents.number(tx, record, "stock_transfer"):
            record.set("status", "draft")
            record.set("completedAt", None)
        origin, target = record.get("fromWarehouseId"), record.get("toWarehouseId")
        service.require_warehouse(tx, origin, "fromWarehouseId")
        service.require_warehouse(tx, target, "toWarehouseId")
        if origin == target:
            raise problems.invalid("toWarehouseId", "O destino deve ser outro depósito.")
        check_items(tx, record, "transferência")

    def before_delete(self, tx, record):
        documents.require_editable(record, "draft")


TRANSFER = Spec(
    entity="StockTransfer",
    model=models.StockTransfer,
    permission="stock",
    guard=TRANSFER_GUARD,
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # TRF-000001
        F("code").in_(Mode.READ_ONLY),
        F("fromWarehouseId", Kind.UUID, attr="from_warehouse_id").with_(NOT_NULL),
        F("toWarehouseId", Kind.UUID, attr="to_warehouse_id").with_(NOT_NULL),
        # draft, completed or cancelled
        F("status").in_(Mode.READ_ONLY).of("draft", "completed", "cancelled").or_("draft"),
        F("completedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("notes").with_(max_len(5000)),
    ],
    children=[
        Child(
            "items",
            models.StockTransferItem,
            "transfer",
            [
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                Dec("quantity", 4).with_(NOT_NULL, decimal_min("0", False), digits(11, 4)),
            ],
            rules=(NOT_EMPTY, max_len(500)),
        )
    ],
    search=["code", "notes"],
    hooks=TransferHooks(),
)


def transfer_lines(record) -> list[Line]:
    return [Line(row.get("productId"), row.get("quantity")) for row in record.children.get("items", [])]


def complete(a: documents.Action) -> None:
    """Moves the stock out of the origin at its average cost and into the destination with that
    cost: draft → completed"""
    if a.status != "draft":
        raise documents.invalid_status(a.status, "concluir")
    transfer, tx = a.record, a.tx
    origin, target = transfer.get("fromWarehouseId"), transfer.get("toWarehouseId")
    service.require_warehouse(tx, origin, "fromWarehouseId")
    service.require_warehouse(tx, target, "toWarehouseId")
    lines = transfer_lines(transfer)
    outs = service.move_lines(tx, origin, OUT, source_of("transfer_out", "stock_transfer", transfer.id), lines)
    # The destination gets the cost the origin had
    ins = [
        Line(line.product, line.quantity, outs[i].unit_cost if outs[i] is not None else None)
        for i, line in enumerate(lines)
    ]
    service.move_lines(tx, target, IN, source_of("transfer_in", "stock_transfer", transfer.id), ins)
    transfer.set("status", "completed")
    transfer.set("completedAt", tx.now)


def cancel(*statuses: str):
    """draft → cancelled (transfers), open or counting → cancelled (counts)"""

    def body(a: documents.Action) -> None:
        if a.status not in statuses:
            raise documents.invalid_status(a.status, "cancelar")
        a.record.set("status", "cancelled")

    return body


def action_view(spec: Spec, guard: str, body):
    class ActionView(View):
        def post(self, request, id):
            return documents.run(request, id, spec, guard, body)

    ActionView.__name__ = f"Action_{spec.entity}_{getattr(body, '__name__', 'body')}"
    return ActionView.as_view()


ITEM_FIELDS = ("expectedQuantity", "countedQuantity", "countedBy", "countedAt")


class InventoryHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if existing is not None:
            documents.require_editable(existing, "open")
        elif documents.number(tx, record, "inventory_count"):
            record.set("status", "open")
            record.set("startedAt", None)
            record.set("closedAt", None)
        # Nothing is counted before the count starts
        for row in record.children.get("items", []):
            for name in ITEM_FIELDS:
                row[name] = None
        service.require_warehouse(tx, record.get("warehouseId"), "warehouseId")
        scope = record.get("scope")
        if scope == "category":
            category = record.get("categoryId")
            if category is None or not ProductCategory.objects.of(tx.tenant).filter(id=category).exists():
                raise problems.invalid("categoryId", "Informe uma categoria existente.")
        selected = scope == "selected"
        if selected == (not record.children.get("items")):
            message = (
                "Informe os produtos da contagem." if selected else "Os itens vêm dos saldos ao iniciar a contagem."
            )
            raise problems.invalid("items", message)
        check_items(tx, record, "contagem")

    def before_delete(self, tx, record):
        documents.require_editable(record, "open")

    def present(self, caller, record, view):
        """difference = counted - expected; null while not counted"""
        from decimal import Decimal

        for item in view.get("items", []):
            counted, expected = item.get("countedQuantity"), item.get("expectedQuantity")
            item["difference"] = (
                scaled(Decimal(counted) - Decimal(expected), 4)
                if counted is not None and expected is not None
                else None
            )


INVENTORY = Spec(
    entity="InventoryCount",
    model=models.InventoryCount,
    permission="inventory",
    guard=INVENTORY_GUARD,
    fields=[
        F("number", Kind.BIGINT).in_(Mode.READ_ONLY),
        # INV-000001
        F("code").in_(Mode.READ_ONLY),
        F("warehouseId", Kind.UUID, attr="warehouse_id").with_(NOT_NULL),
        # full: every product with stock control; category: those of categoryId and below;
        # selected: the items given
        F("scope").with_(NOT_NULL, pattern("full|category|selected")).or_("full"),
        F("categoryId", Kind.UUID, attr="category_id"),
        # open, counting, closed or cancelled
        F("status").in_(Mode.READ_ONLY).of("open", "counting", "closed", "cancelled").or_("open"),
        F("startedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("closedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
        F("notes").with_(max_len(5000)),
    ],
    # Expected when the count starts, counted by PUT /items
    children=[
        Child(
            "items",
            models.InventoryCountItem,
            "inventory_count",
            [
                F("productId", Kind.UUID, attr="product_id").with_(NOT_NULL),
                # The balance when the count started
                Dec("expectedQuantity", 4).in_(Mode.READ_ONLY),
                Dec("countedQuantity", 4).in_(Mode.READ_ONLY),
                F("countedBy", Kind.UUID).in_(Mode.READ_ONLY),
                F("countedAt", Kind.INSTANT).in_(Mode.READ_ONLY),
            ],
            rules=(max_len(20000),),
        )
    ],
    search=["code", "notes"],
    hooks=InventoryHooks(),
)


def warehouse_balances(tx, warehouse) -> dict:
    """The quantity of each product in the warehouse"""
    rows = models.StockBalance.objects.of(tx.tenant).filter(warehouse_id=warehouse)
    return dict(rows.values_list("product_id", "quantity"))


def expected_of(balances: dict, product):
    from decimal import Decimal

    return balances.get(product, Decimal("0.0000"))


def item_row(product, expected) -> dict:
    row = INVENTORY.children[0].row()
    row["productId"], row["expectedQuantity"] = product, expected
    return row


def start(a: documents.Action) -> None:
    """The snapshot of the balances: open → counting"""
    if a.status != "open":
        raise documents.invalid_status(a.status, "iniciar")
    count, tx = a.record, a.tx
    warehouse = count.get("warehouseId")
    service.require_warehouse(tx, warehouse, "warehouseId")
    rows = count.children.get("items", [])
    if count.get("scope") == "selected":
        products = [row["productId"] for row in rows if row.get("productId")]
    else:
        query = Product.objects.of(tx.tenant).filter(controls_stock=True, active=True)
        if count.get("scope") == "category":
            query = query.filter(category_id__in=subtree(tx.tenant, count.get("categoryId")))
        products = list(query.order_by("name").values_list("id", flat=True))
    balances = warehouse_balances(tx, warehouse)
    items = []
    for product in products:
        row = next((r for r in rows if r.get("productId") == product), None) or item_row(product, None)
        row["productId"] = product
        row["expectedQuantity"] = expected_of(balances, product)
        items.append(row)
    count.children["items"] = items
    count.set("status", "counting")
    count.set("startedAt", tx.now)


def close(a: documents.Action) -> None:
    """Adjusts the differences: counting → closed; items not counted are left as they are"""
    if a.status != "counting":
        raise documents.invalid_status(a.status, "fechar")
    count, tx = a.record, a.tx
    ins, outs = [], []
    for row in count.children.get("items", []):
        counted, expected = row.get("countedQuantity"), row.get("expectedQuantity")
        if counted is None or expected is None or counted == expected:
            continue
        line = Line(row["productId"], abs(counted - expected))
        (ins if counted > expected else outs).append(line)
    source = source_of("inventory", "inventory_count", count.id)
    warehouse = count.get("warehouseId")
    # The count is the truth: it may take the balance below zero
    service.move_lines(tx, warehouse, IN, source, ins, allow_negative=True)
    service.move_lines(tx, warehouse, OUT, source, outs, allow_negative=True)
    count.set("status", "closed")
    count.set("closedAt", tx.now)


class CountItems(View):
    """Records the counts; a product out of the snapshot (found on the shelf) joins the count with
    its current balance"""

    def put(self, request, id):
        # The body is checked first, before the action
        access.authenticate(request)
        body = body_of(request)
        if body is None:
            raise problems.invalid("counts", "não deve ser nulo")
        raw = items_of(required(body))
        errs = Errors()
        lines = []
        if not raw:
            errs.add("items", "não deve estar vazio")
        for i, item in enumerate(raw or []):
            p = f"items[{i}]"
            if item is None:
                errs.add(p, "não deve ser nulo")
                continue
            product = typed(item, "productId", Kind.UUID, p + ".productId")
            counted = typed(item, "countedQuantity", Kind.DECIMAL, p + ".countedQuantity")
            if product is None:
                errs.add(p + ".productId", "não deve ser nulo")
            check(errs, p + ".countedQuantity", counted, [NOT_NULL, decimal_min("0")])
            lines.append((product, counted))
        errs.check()

        def body_(a: documents.Action) -> None:
            if a.status != "counting":
                raise documents.invalid_status(a.status, "contar")
            count, tx = a.record, a.tx
            rows = count.children["items"]
            balances = None
            for i, (product, counted) in enumerate(lines):
                row = next((r for r in rows if r.get("productId") == product), None)
                if row is None:
                    field = f"items[{i}].productId"
                    info = service.product(tx, product)
                    if info is None:
                        raise problems.invalid(field, "Produto não encontrado.")
                    if not info.controls_stock:
                        raise problems.invalid(field, info.sku + " não controla estoque.")
                    if balances is None:
                        balances = warehouse_balances(tx, count.get("warehouseId"))
                    row = item_row(product, expected_of(balances, product))
                    row["id"] = new_id()
                    rows.append(row)
                row["countedQuantity"] = counted
                row["countedBy"] = a.caller.user_id
                row["countedAt"] = tx.now

        return documents.run(request, id, INVENTORY, INVENTORY_GUARD, body_)


urlpatterns = [
    path("v1/stock/transfers/<str:id>/complete", action_view(TRANSFER, TRANSFER_GUARD, complete)),
    path("v1/stock/transfers/<str:id>/cancel", action_view(TRANSFER, TRANSFER_GUARD, cancel("draft"))),
    *routes("stock/transfers", TRANSFER),
    path("v1/inventory-counts/<str:id>/start", action_view(INVENTORY, INVENTORY_GUARD, start)),
    path("v1/inventory-counts/<str:id>/items", CountItems.as_view()),
    path("v1/inventory-counts/<str:id>/close", action_view(INVENTORY, INVENTORY_GUARD, close)),
    path("v1/inventory-counts/<str:id>/cancel", action_view(INVENTORY, INVENTORY_GUARD, cancel("open", "counting"))),
    *routes("inventory-counts", INVENTORY),
]
