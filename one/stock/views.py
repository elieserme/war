"""
Balances, movements and manual adjustments of the stock (docs/04 §6), as the Go API's
stock/stock.go; every change goes through stock.service. Costs are null for whoever cannot see
them (products.view_cost).
"""

from datetime import timedelta

from django.db.models import Q
from django.urls import path

from core import access, problems
from core.audit import Tx
from core.http import (
    body_of,
    created_json,
    date_param,
    flag,
    ok,
    origin_of,
    page_response,
    paging,
    required,
    text_param,
    uuid_param,
)
from core.ids import new_id, path_id
from core.json import instant, scaled
from core.resources import View
from core.spec import NOT_NULL, Errors, Kind, check, decimal_min, items_of, max_len, pattern, typed
from core.text import start_of_day
from registers.catalog import subtree
from registers.models import Product
from registers.products import VIEW_COST
from stock import service
from stock.models import StockBalance, StockMovement
from stock.service import IN, OUT, Line, Source, amount


def cost(value, places: int, with_cost: bool):
    return scaled(amount(value), places) if with_cost else None


def balances(tenant: str, f: dict, page=None, with_cost=False):
    """The balances of the filter, by product name: the page and the total"""
    query = StockBalance.objects.of(tenant).select_related("product", "warehouse")
    if f.get("warehouse"):
        query = query.filter(warehouse_id=f["warehouse"])
    if f.get("store"):
        query = query.filter(warehouse__store_id=f["store"])
    if f.get("products"):
        query = query.filter(product_id__in=f["products"])
    if f.get("category"):
        query = query.filter(product__category_id__in=subtree(tenant, f["category"]))
    text = (f.get("q") or "").strip()
    if text:
        query = query.filter(
            Q(product__name__unaccent__icontains=text)
            | Q(product__sku__unaccent__icontains=text)
            | Q(product__barcode__unaccent__icontains=text)
        )
    if f.get("below_min"):
        from django.db.models import F

        query = query.filter(quantity__lt=F("product__min_stock"))
    if f.get("non_zero"):
        query = query.exclude(quantity=0)
    total = query.count()
    query = query.order_by("product__name", "warehouse__code", "id")
    if page is not None:
        query = query[page[0] * page[1] : page[0] * page[1] + page[1]]
    items = []
    for b in query:
        items.append(
            {
                "productId": str(b.product_id),
                "sku": b.product.sku,
                "name": b.product.name,
                "warehouseId": str(b.warehouse_id),
                "warehouseCode": b.warehouse.code,
                "warehouseName": b.warehouse.name,
                "storeId": str(b.warehouse.store_id),
                "quantity": scaled(b.quantity, 4),
                "reserved": scaled(b.reserved_quantity, 4),
                "available": scaled(b.quantity - b.reserved_quantity, 4),
                "averageCost": cost(b.average_cost, 4, with_cost),
                "minStock": scaled(b.product.min_stock, 4),
                "lastMovementAt": instant(b.last_movement_at) if b.last_movement_at else None,
            }
        )
    return items, total


def movements(tenant: str, f: dict, page=None, with_cost=False):
    """The movements of the filter, newest first: the page and the total"""
    query = StockMovement.objects.of(tenant).select_related("product", "warehouse")
    for key, attr in (("product", "product_id"), ("warehouse", "warehouse_id"), ("source", "source_id")):
        if f.get(key):
            query = query.filter(**{attr: f[key]})
    for key in ("reason", "direction", "source_type"):
        if f.get(key):
            query = query.filter(**{key: f[key]})
    if f.get("from"):
        query = query.filter(occurred_at__gte=start_of_day(f["from"]))
    if f.get("to"):
        query = query.filter(occurred_at__lt=start_of_day(f["to"] + timedelta(days=1)))
    if "ids" in f:
        query = query.filter(id__in=f["ids"])
    total = query.count()
    query = query.order_by("-occurred_at", "-id")
    if page is not None:
        query = query[page[0] * page[1] : page[0] * page[1] + page[1]]
    items = []
    for m in query:
        items.append(
            {
                "id": str(m.id),
                "productId": str(m.product_id),
                "sku": m.product.sku,
                "name": m.product.name,
                "warehouseId": str(m.warehouse_id),
                "warehouseCode": m.warehouse.code,
                "direction": m.direction,
                "reason": m.reason,
                "quantity": scaled(m.quantity, 4),
                "unitCost": cost(m.unit_cost, 4, with_cost),
                "totalCost": cost(m.total_cost, 2, with_cost),
                "balanceAfter": scaled(m.balance_after, 4),
                "averageCostAfter": cost(m.average_cost_after, 4, with_cost),
                "sourceType": m.source_type,
                "sourceId": str(m.source_id) if m.source_id else None,
                "reversalOf": str(m.reversal_of_id) if m.reversal_of_id else None,
                "notes": m.notes,
                "occurredAt": instant(m.occurred_at),
                "createdBy": str(m.created_by) if m.created_by else None,
            }
        )
    return items, total


def views_of(caller, ids) -> list[dict]:
    """The given movements, in the given order"""
    if not ids:
        return []
    items, _ = movements(caller.company(), {"ids": ids}, None, caller.can(VIEW_COST))
    by_id = {item["id"]: item for item in items}
    return [by_id[str(i)] for i in ids if str(i) in by_id]


# How many productId a list of balances takes
MAX_PRODUCTS = 100


def product_ids(o) -> list:
    """The productId of the query (repeatable, the cards of a list in one call); 400 for one that is
    not a UUID or for more than MAX_PRODUCTS"""
    from core.ids import parse_uuid

    ids = []
    for text in o.values("productId"):
        if not text.strip():
            continue
        parsed = parse_uuid(text.strip())
        if parsed is None:
            raise problems.bad_request("Valor inválido no filtro 'productId'.")
        ids.append(parsed)
    if len(ids) > MAX_PRODUCTS:
        raise problems.bad_request(f"No máximo {MAX_PRODUCTS} valores no filtro 'productId'.")
    return ids


class Balances(View):
    """The balance of each product in each warehouse, by product name"""

    def get(self, request):
        caller, tenant = access.start(request, "stock.read")
        o = origin_of(request)
        page, size = paging(o)
        f = {
            "warehouse": uuid_param(o, "warehouseId"),
            "store": uuid_param(o, "storeId"),
            "products": product_ids(o),
            "category": uuid_param(o, "categoryId"),
            "q": text_param(o, "q"),
            "below_min": flag(o, "belowMin"),
            "non_zero": flag(o, "nonZero"),
        }
        items, total = balances(tenant, f, (page, size), caller.can(VIEW_COST))
        return page_response(o, items, page, size, total)


def movement_filter(o, **fixed) -> dict:
    f = {
        "product": uuid_param(o, "productId"),
        "warehouse": uuid_param(o, "warehouseId"),
        "reason": text_param(o, "reason"),
        "direction": text_param(o, "direction"),
        "source_type": text_param(o, "sourceType"),
        "source": uuid_param(o, "sourceId"),
        "from": date_param(o, "dateFrom"),
        "to": date_param(o, "dateTo"),
    }
    f.update(fixed)
    return f


class Movements(View):
    """The stock movements, newest first"""

    def get(self, request):
        caller, tenant = access.start(request, "stock.read")
        o = origin_of(request)
        page, size = paging(o)
        items, total = movements(tenant, movement_filter(o), (page, size), caller.can(VIEW_COST))
        return page_response(o, items, page, size, total)


def require_product(tenant: str, id_) -> None:
    if not Product.objects.of(tenant).filter(id=id_).exists():
        raise problems.not_found()


class ProductStock(View):
    """The balance of the product in each warehouse"""

    def get(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "stock.read", id)
        require_product(tenant, id_)
        items, _ = balances(tenant, {"products": [id_]}, None, caller.can(VIEW_COST))
        return ok(items)


class ProductMovements(View):
    """The kardex: the movements of the product, newest first"""

    def get(self, request, id):
        caller = access.authenticate(request)
        id_ = path_id(id)
        caller.require("stock.read")
        o = origin_of(request)
        page, size = paging(o)
        f = {
            "product": id_,
            "warehouse": uuid_param(o, "warehouseId"),
            "reason": text_param(o, "reason"),
            "from": date_param(o, "dateFrom"),
            "to": date_param(o, "dateTo"),
        }
        tenant = caller.company()
        require_product(tenant, id_)
        items, total = movements(tenant, f, (page, size), caller.can(VIEW_COST))
        return page_response(o, items, page, size, total)


ADJUSTMENT_REASONS = "adjustment|loss|internal_use|initial"


class Adjustments(View):
    """A manual adjustment: newQuantity moves the difference to the current balance; otherwise
    direction and quantity (loss and internal_use only go out, initial only in). The movements
    share the id of the adjustment as their sourceId (sourceType manual)."""

    def post(self, request):
        caller = access.authenticate(request)
        body = body_of(request)
        if body is None:
            raise problems.invalid("adjustment", "não deve ser nulo")
        body = required(body)
        warehouse = typed(body, "warehouseId", Kind.UUID, "warehouseId")
        reason = typed(body, "reason", Kind.TEXT, "reason")
        raw = items_of(body)
        items = []
        errs = Errors()
        if warehouse is None:
            errs.add("warehouseId", "não deve ser nulo")
        check(errs, "reason", reason, [NOT_NULL, pattern(ADJUSTMENT_REASONS)])
        if not raw:
            errs.add("items", "não deve estar vazio")
        elif len(raw) > 500:
            errs.add("items", "tamanho deve ser entre 0 e 500")
        at_least_zero = [decimal_min("0")]
        for i, item in enumerate(raw or []):
            p = f"items[{i}]"
            if item is None:
                errs.add(p, "não deve ser nulo")
                items.append(None)
                continue
            parsed = {
                "productId": typed(item, "productId", Kind.UUID, p + ".productId"),
                "direction": typed(item, "direction", Kind.TEXT, p + ".direction"),
                "quantity": typed(item, "quantity", Kind.DECIMAL, p + ".quantity"),
                "newQuantity": typed(item, "newQuantity", Kind.DECIMAL, p + ".newQuantity"),
                "unitCost": typed(item, "unitCost", Kind.DECIMAL, p + ".unitCost"),
                "notes": typed(item, "notes", Kind.TEXT, p + ".notes"),
            }
            items.append(parsed)
            if parsed["productId"] is None:
                errs.add(p + ".productId", "não deve ser nulo")
            check(errs, p + ".direction", parsed["direction"], [pattern("in|out")])
            check(errs, p + ".quantity", parsed["quantity"], [decimal_min("0", False)])
            check(errs, p + ".newQuantity", parsed["newQuantity"], at_least_zero)
            check(errs, p + ".unitCost", parsed["unitCost"], at_least_zero)
            check(errs, p + ".notes", parsed["notes"], [max_len(5000)])
        errs.check()
        tenant = caller.allow("stock.adjust")
        id_ = new_id()
        made = []
        with Tx(tenant, caller.user_id) as tx:
            service.require_warehouse(tx, warehouse, "warehouseId")
            shortages = {}
            for i in sorted(range(len(items)), key=lambda n: items[n]["productId"].bytes):
                try:
                    moved = adjust_one(tx, reason, warehouse, items[i], i, id_)
                except problems.Problem as problem:
                    if problem.code != "insufficient_stock":
                        raise
                    shortages[f"items[{i}]"] = next(iter(problem.errors.values()))
                    continue
                if moved is not None:
                    made.append(moved)
            if shortages:
                raise service.insufficient(shortages)
        return created_json({"id": str(id_), "movements": views_of(caller, made)})


def adjust_one(tx, reason: str, warehouse, item: dict, index: int, id_):
    field = f"items[{index}]"
    info = service.product(tx, item["productId"])
    if info is None:
        raise problems.invalid(field + ".productId", "Produto não encontrado.")
    if not info.controls_stock:
        raise problems.invalid(field + ".productId", info.sku + " não controla estoque.")
    direction = {"loss": OUT, "internal_use": OUT, "initial": IN}.get(reason) or item["direction"] or ""
    if item["direction"] is not None and direction and item["direction"] != direction:
        raise problems.invalid(field + ".direction", "Este motivo só permite " + direction + ".")
    quantity = item["quantity"]
    if item["newQuantity"] is not None:
        balance = service.lock_balance(tx, info.id, warehouse)
        difference = item["newQuantity"] - balance.quantity
        if difference == 0:
            return None
        by_difference = IN if difference > 0 else OUT
        if direction and direction != by_difference:
            raise problems.invalid(field + ".newQuantity", "Este motivo só permite " + direction + ".")
        direction, quantity = by_difference, abs(difference)
    elif not direction or quantity is None:
        raise problems.invalid(field, "Informe newQuantity, ou direction e quantity.")
    unit_cost = item["unitCost"]
    if unit_cost is None and direction == IN:
        balance = service.lock_balance(tx, info.id, warehouse)
        unit_cost = balance.average_cost if balance.average_cost > 0 else info.cost_price
    line = Line(info.id, quantity, unit_cost, item["notes"])
    moved = service.move_lines(tx, warehouse, direction, service.source_of(reason, "manual", id_), [line])
    return moved[0].id if moved[0] is not None else None


class Reverse(View):
    """Reverses a manual movement with the opposite one (reason reversal), once"""

    def post(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, "stock.adjust", id)
        made = []
        with Tx(tenant, caller.user_id) as tx:
            m = StockMovement.objects.of(tenant).filter(id=id_).first()
            if m is None:
                raise problems.not_found()
            if m.source_type != "manual" or m.reason == "reversal":
                raise problems.conflict(
                    "not_reversible",
                    "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.",
                )
            if StockMovement.objects.of(tenant).filter(reversal_of_id=id_).exists():
                raise problems.conflict("already_reversed", "Este movimento já foi estornado.")
            opposite = OUT if m.direction == IN else IN
            line = Line(m.product_id, m.quantity, amount(m.unit_cost), "Estorno")
            source = Source("reversal", "manual", m.source_id, id_)
            moved = service.move_lines(tx, m.warehouse_id, opposite, source, [line])
            if moved[0] is not None:
                made.append(moved[0].id)
        views = views_of(caller, made)
        if not views:
            raise problems.not_found()
        return ok(views[-1])


urlpatterns = [
    path("v1/stock/balances", Balances.as_view()),
    path("v1/stock/movements", Movements.as_view()),
    path("v1/stock/adjustments", Adjustments.as_view()),
    path("v1/stock/movements/<str:id>/reverse", Reverse.as_view()),
    path("v1/products/<str:id>/stock", ProductStock.as_view()),
    path("v1/products/<str:id>/movements", ProductMovements.as_view()),
]
