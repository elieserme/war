"""
The catalog of docs/04 §12.2, in its order (GET /v1/reports lists the ones the caller may emit),
as the Go API's reports/catalog.go, every query through the ORM.

A new report is an entry of CATALOG and its query:

 1. the entry: id (the path, /v1/reports/<id>), title and description (shown in the catalog),
    file_name (of the CSV and the PDF), access (the permission; with_cost to also need
    products.view_cost), columns (col for text; typed for MONEY, QUANTITY, PERCENT..., which
    the CSV and the PDF format), params (of, flag, choice: checked and parsed before the query,
    422 when wrong), group to put the rows under headers with subtotals, and landscape for a
    wide PDF
 2. the query, (c: Context) -> Data: read the params (c.uuid, c.flag, c.string_or...),
    describe each one given with c.filter (the PDF prints them on top), query the models of
    c.tenant and answer the rows (dicts, "group" for the group of a row) with the columns of
    the entry
 3. a test in tests/test_reports.py: the three formats come from the same Data, so testing the
    JSON covers the query, and the PDF and CSV need only a smoke check

The dates and the day boundaries of the reports are those of São Paulo.
"""

from __future__ import annotations

from datetime import date, timedelta
from decimal import Decimal
from uuid import UUID

from django.db.models import Count, DecimalField, ExpressionWrapper, F, OuterRef, Q, Subquery, Sum, Value
from django.db.models.functions import Coalesce, Collate
from django.utils import timezone

from core import enums, problems
from core.text import sao_paulo_today
from finance.service import amount
from reports.base import (
    DATE,
    DATETIME,
    HUNDRED,
    INTEGER,
    MONEY,
    PERCENT,
    QUANTITY,
    SAO_PAULO,
    Access,
    Context,
    Data,
    Report,
    brl,
    cell_text,
    choice,
    col,
    day,
    div_round,
    enumerated,
    flag,
    listed,
    money,
    need,
    number,
    of,
    round_to,
    summed,
    typed,
    without,
)

SALES_VIEW_ALL = "sales.view_all"
CASH_READ_ALL = "cash_sessions.read_all"
VIEW_COST = "products.view_cost"
ZERO2 = Decimal("0.00")
DECIMALS = DecimalField(max_digits=30, decimal_places=8)


def dec(value) -> Decimal:
    return amount(value) if value is not None else Decimal(0)


def zero_or(expression):
    return Coalesce(expression, Value(Decimal(0)), output_field=DECIMALS)


def minus(a: str, b: str):
    return ExpressionWrapper(F(a) - F(b), output_field=DECIMALS)


def times(a: str, b: str):
    return ExpressionWrapper(F(a) * F(b), output_field=DECIMALS)


def models():
    """The models, imported when a report runs (the apps import each other)"""
    from finance import models as finance
    from purchases import models as purchases
    from registers import models as registers
    from sales import models as sales
    from services import models as services
    from stock import models as stock

    return registers, stock, sales, finance, purchases, services


def completed_sales(c: Context, query, prefix: str = ""):
    """Completed in the period, in the store; without sales.view_all, only the user's own sales"""
    query = query.filter(
        **{
            prefix + "status": "completed",
            prefix + "completed_at__gte": c.start(),
            prefix + "completed_at__lt": c.end(),
        }
    )
    if c.uuid("storeId") is not None:
        query = query.filter(**{prefix + "store_id": c.uuid("storeId")})
    if not c.can(SALES_VIEW_ALL):
        query = query.filter(**{prefix + "seller_id": c.user_id})
    return query


def columns(report_id: str):
    return list(next(r for r in CATALOG if r.id == report_id).columns)


def price_list(c: Context) -> Data:
    """The products by category with the price in force; with withStock, what is available in
    the store; with withCost (products.view_cost), the average cost and the margin over the
    price"""
    registers, stock, *_ = models()
    c.filter("Categoria", c.name_of(registers.ProductCategory, "categoryId"))
    c.filter("Marca", c.name_of(registers.Brand, "brandId"))
    store = c.name_of(registers.Store, "storeId")
    with_stock = c.flag("withStock")
    with_cost = c.flag("withCost") and c.can(VIEW_COST)
    if with_stock:
        c.filter("Estoque", store or "todas as lojas")
    kind = c.string_or("kind", "all")
    query = registers.Product.objects.of(c.tenant)
    if kind != "all":
        c.filter("Tipo", "serviços" if kind == "service" else "produtos")
        query = query.filter(kind=kind)
    if (categories := c.categories()) is not None:
        query = query.filter(category_id__in=categories)
    if c.uuid("brandId") is not None:
        query = query.filter(brand_id=c.uuid("brandId"))
    if c.flag("activeOnly"):
        query = query.filter(active=True)
    by = "sku" if c.string_or("orderBy", "") == "sku" else "name"
    query = query.order_by(
        F("category__name").asc(nulls_last=True), Collate("category__name", "C"), Collate(by, "C")
    ).values_list(
        "category__name",
        "sku",
        "barcode",
        "name",
        "unit__code",
        "sale_price",
        "promo_price",
        "promo_starts_at",
        "promo_ends_at",
        "kind",
        "average_cost",
        "id",
    )
    available = stock_available(c, c.uuid("storeId")) if with_stock else {}
    now = timezone.now()
    rows = []
    for category, sku, barcode, name, unit, sale, promo, starts, ends, product_kind, cost, id_ in query:
        sale = dec(sale)
        price = sale
        if promo is not None and (starts is None or starts <= now) and (ends is None or ends > now):
            price = dec(promo)
        row = {
            "group": category or "Sem categoria",
            "sku": sku,
            "barcode": barcode,
            "name": name,
            "unit": unit,
            "salePrice": sale,
            "promoPrice": price if price != sale else None,
        }
        if with_stock:
            row["available"] = None if product_kind == "service" else available.get(id_, Decimal(0))
        if with_cost:
            cost = dec(cost)
            row["cost"] = cost
            row["margin"] = div_round((price - cost) * HUNDRED, price, 2) if price else None
        rows.append(row)
    hidden = ([] if with_stock else ["available"]) + ([] if with_cost else ["cost", "margin"])
    return Data(without(columns("price-list"), *hidden), rows)


def stock_available(c: Context, store) -> dict[UUID, Decimal]:
    """Physical less reserved, in the warehouses of the store (or all)"""
    _, stock, *_ = models()
    query = stock.StockBalance.objects.filter(tenant_id=c.tenant)
    if store is not None:
        query = query.filter(warehouse__store_id=store)
    totals = query.values("product_id").annotate(available=Sum(minus("quantity", "reserved_quantity")))
    return {t["product_id"]: t["available"] for t in totals}


def stock_position(c: Context) -> Data:
    """By product and warehouse, the physical, reserved and available quantities against the
    minimum"""
    registers, stock, *_ = models()
    c.filter("Depósito", c.name_of(registers.Warehouse, "warehouseId"))
    c.filter("Categoria", c.name_of(registers.ProductCategory, "categoryId"))
    query = stock.StockBalance.objects.filter(tenant_id=c.tenant)
    if c.uuid("warehouseId") is not None:
        query = query.filter(warehouse_id=c.uuid("warehouseId"))
    if (categories := c.categories()) is not None:
        query = query.filter(product__category_id__in=categories)
    if c.flag("nonZero"):
        query = query.exclude(quantity=0)
    if c.flag("belowMin"):
        c.filter("Situação", "abaixo do mínimo")
        query = query.filter(product__min_stock__gt=0).filter(
            quantity__lt=F("product__min_stock") + F("reserved_quantity")
        )
    query = query.order_by("product__name", "warehouse__name").values_list(
        "product__sku",
        "product__name",
        "product__unit__code",
        "warehouse__name",
        "quantity",
        "reserved_quantity",
        "product__min_stock",
        "product__location",
    )
    rows = [
        {
            "sku": sku,
            "name": name,
            "unit": unit,
            "warehouse": warehouse,
            "quantity": quantity,
            "reserved": reserved,
            "available": quantity - reserved,
            "minStock": minimum,
            "location": location,
        }
        for sku, name, unit, warehouse, quantity, reserved, minimum, location in query
    ]
    return Data(columns("stock-position"), rows)


def stock_valuation(c: Context) -> Data:
    """quantity × average cost by product, with subtotals by category and the total. Being all
    cost, it needs products.view_cost too"""
    registers, stock, *_ = models()
    c.filter("Depósito", c.name_of(registers.Warehouse, "warehouseId"))
    c.filter("Categoria", c.name_of(registers.ProductCategory, "categoryId"))
    # The cost of each warehouse's balance, so a product in two warehouses has their mean
    query = stock.StockBalance.objects.filter(tenant_id=c.tenant, quantity__gt=0)
    if c.uuid("warehouseId") is not None:
        query = query.filter(warehouse_id=c.uuid("warehouseId"))
    if (categories := c.categories()) is not None:
        query = query.filter(product__category_id__in=categories)
    query = (
        query.values("product_id", "product__category__name", "product__sku", "product__name", "product__unit__code")
        .annotate(quantity_sum=Sum("quantity"), value=Sum(times("quantity", "average_cost")))
        .order_by(F("product__category__name").asc(nulls_last=True), "product__name")
    )
    rows = []
    for each in query:
        quantity = each["quantity_sum"]
        total = round_to(each["value"], 2)
        rows.append(
            {
                "group": each["product__category__name"] or "Sem categoria",
                "sku": each["product__sku"],
                "name": each["product__name"],
                "unit": each["product__unit__code"],
                "quantity": quantity,
                "averageCost": div_round(total, quantity, 4),
                "total": total,
            }
        )
    return Data(columns("stock-valuation"), rows)


def document_models():
    registers, stock, sales, finance, purchases, services = models()
    return {
        "sales_order": sales.SalesOrder,
        "purchase_receipt": purchases.PurchaseReceipt,
        "service_order": services.ServiceOrder,
        "stock_transfer": stock.StockTransfer,
        "inventory_count": stock.InventoryCount,
    }


def stock_movements(c: Context) -> Data:
    """The kardex: by product and warehouse, the balance before the period, each movement with
    its document and the balance after it, and the balance at the end"""
    registers, stock, *_ = models()
    c.filter("Produto", c.name_of(registers.Product, "productId"))
    c.filter("Depósito", c.name_of(registers.Warehouse, "warehouseId"))
    c.filter("Motivo", enums.label("stockMovementReason", c.string("reason")))
    cost = c.can(VIEW_COST)
    query = stock.StockMovement.objects.filter(tenant_id=c.tenant, occurred_at__gte=c.start(), occurred_at__lt=c.end())
    before = stock.StockMovement.objects.filter(tenant_id=c.tenant, occurred_at__lt=c.start())
    for name, attr in (("productId", "product_id"), ("warehouseId", "warehouse_id")):
        if c.uuid(name) is not None:
            query = query.filter(**{attr: c.uuid(name)})
            before = before.filter(**{attr: c.uuid(name)})
    if c.string("reason") is not None:
        query = query.filter(reason=c.string("reason"))
    found = list(
        query.order_by("product__name", "warehouse__name", "occurred_at", "id").values(
            "product_id",
            "warehouse_id",
            "direction",
            "reason",
            "quantity",
            "balance_after",
            "average_cost_after",
            "source_type",
            "source_id",
            "notes",
            "occurred_at",
            "product__sku",
            "product__name",
            "warehouse__name",
        )
    )
    codes = {}
    for source_type, model in document_models().items():
        ids = {m["source_id"] for m in found if m["source_type"] == source_type and m["source_id"]}
        if ids:
            for id_, code in model.objects.of(c.tenant).filter(id__in=ids).values_list("id", "code"):
                codes[(source_type, id_)] = code
    opening = {
        (b["product_id"], b["warehouse_id"]): b["balance_after"]
        for b in before.order_by("product_id", "warehouse_id", "-occurred_at", "-id")
        .distinct("product_id", "warehouse_id")
        .values("product_id", "warehouse_id", "balance_after")
    }
    rows: list[dict] = []
    current, last = None, None

    def closing():
        if last is not None:
            rows.append(last)
            rows.append({"group": last["group"], "reason": "Saldo final", "balance": last["balance"]})

    for m in found:
        group = f"{m['product__sku']} — {m['product__name']} · {m['warehouse__name']}"
        if group != current:
            closing()
            last = None
            current = group
            balance = opening.get((m["product_id"], m["warehouse_id"]), Decimal(0))
            rows.append({"group": group, "reason": "Saldo inicial", "balance": balance})
        elif last is not None:
            rows.append(last)
        incoming = m["direction"] == "in"
        last = {
            "group": group,
            "occurredAt": m["occurred_at"],
            "reason": enums.label("stockMovementReason", m["reason"]),
            "document": codes.get((m["source_type"], m["source_id"])),
            "notes": m["notes"],
            "in": m["quantity"] if incoming else None,
            "out": None if incoming else m["quantity"],
            "balance": m["balance_after"],
        }
        if cost:
            last["averageCost"] = dec(m["average_cost_after"])
    closing()
    cols = columns("stock-movements")
    return Data(cols if cost else without(cols, "averageCost"), rows)


def low_stock(c: Context) -> Data:
    """The products whose available quantity is below the minimum, with the suggested purchase
    up to the maximum (or the minimum, without one)"""
    registers, stock, *_ = models()
    c.filter("Depósito", c.name_of(registers.Warehouse, "warehouseId"))
    balances = stock.StockBalance.objects.filter(tenant_id=c.tenant, product_id=OuterRef("id"))
    if c.uuid("warehouseId") is not None:
        balances = balances.filter(warehouse_id=c.uuid("warehouseId"))
    available = (
        balances.values("product_id").annotate(total=Sum(minus("quantity", "reserved_quantity"))).values("total")
    )
    # Products without a balance have nothing available
    query = (
        registers.Product.objects.of(c.tenant)
        .filter(active=True, controls_stock=True, kind="product", min_stock__gt=0)
        .annotate(available=zero_or(Subquery(available, output_field=DECIMALS)))
        .order_by("name")
        .values_list("sku", "name", "unit__code", "min_stock", "max_stock", "available")
    )
    rows = []
    for sku, name, unit, minimum, maximum, free in query:
        free = round_to(free, 4)
        if free >= minimum:
            continue
        target = maximum if maximum is not None else minimum
        rows.append(
            {
                "sku": sku,
                "name": name,
                "unit": unit,
                "available": free,
                "minStock": minimum,
                "maxStock": maximum,
                "suggestion": max(target - free, Decimal("0.0000")),
            }
        )
    return Data(columns("low-stock"), rows)


def count_sheet(c: Context) -> Data:
    """The items of an inventory with a blank space for the quantity counted by hand. The
    expected quantity is not printed, so the count is blind"""
    _, stock, *_ = models()
    count = stock.InventoryCount.objects.of(c.tenant).filter(id=c.uuid("countId")).first()
    if count is None:
        raise problems.not_found()
    c.filter("Inventário", count.code)
    c.filter("Depósito", count.warehouse.name if count.warehouse_id else None)
    items = (
        stock.InventoryCountItem.objects.of(c.tenant)
        .filter(inventory_count_id=count.id)
        .order_by(F("product__location").asc(nulls_last=True), "product__name")
        .values_list("product__sku", "product__barcode", "product__name", "product__unit__code", "product__location")
    )
    rows = [
        {
            "sku": sku,
            "barcode": barcode,
            "name": name,
            "unit": unit,
            "location": location,
            "counted": "_______________",
        }
        for sku, barcode, name, unit, location in items
    ]
    return Data(columns("inventory-count-sheet"), rows)


def share(part: Decimal, whole: Decimal) -> str:
    value = div_round(part * HUNDRED, whole, 2) if whole else ZERO2
    return f"{value:.2f}".replace(".", ",") + "%"


def abc_curve(c: Context) -> Data:
    """(docs/04 §12.3) The products of the completed sales of the period by the criterion, each
    with its share and the accumulated one, classified A up to thresholdA, B up to thresholdB
    and C after. The last product takes the rounding so the accumulated closes at 100,00%"""
    registers, _, sales, *_ = models()
    criterion = c.string_or("criterion", "revenue")
    cost = c.can(VIEW_COST)
    if criterion == "margin" and not cost:
        raise problems.forbidden("forbidden", "Permissão necessária: products.view_cost")
    limit_a, limit_b = c.decimal("thresholdA"), c.decimal("thresholdB")
    if limit_a <= 0 or limit_a > limit_b or limit_b > HUNDRED:
        raise problems.invalid("thresholdB", "Use 0 < thresholdA ≤ thresholdB ≤ 100.")
    c.filter("Critério", {"quantity": "quantidade", "margin": "margem"}.get(criterion, "faturamento"))
    c.filter("Loja", c.name_of(registers.Store, "storeId"))
    c.filter("Categoria", c.name_of(registers.ProductCategory, "categoryId"))
    c.filter("Classes", f"A até {limit_a.normalize():f}%, B até {limit_b.normalize():f}%")
    categories = c.categories()
    items = sales.SalesOrderItem.objects.of(c.tenant).filter(
        sales_order__status="completed",
        sales_order__completed_at__gte=c.start(),
        sales_order__completed_at__lt=c.end(),
    )
    if c.uuid("storeId") is not None:
        items = items.filter(sales_order__store_id=c.uuid("storeId"))
    if categories is not None:
        items = items.filter(product__category_id__in=categories)
    net = minus("total", "apportioned_discount")
    found = items.values("product_id", "product__sku", "product__name").annotate(
        sold=Sum("quantity"),
        revenue=Sum(net),
        profit=Sum(
            ExpressionWrapper(
                F("total") - F("apportioned_discount") - F("quantity") * F("unit_cost"), output_field=DECIMALS
            )
        ),
    )
    products, seen = [], set()
    for each in found:
        seen.add(each["product_id"])
        products.append(
            {
                "sku": each["product__sku"],
                "name": each["product__name"],
                "quantity": each["sold"],
                "revenue": round_to(each["revenue"], 2),
                "margin": round_to(each["profit"], 2),
            }
        )
    if c.flag("includeZero"):
        others = registers.Product.objects.of(c.tenant).filter(active=True)
        if categories is not None:
            others = others.filter(category_id__in=categories)
        for id_, sku, name in others.values_list("id", "sku", "name"):
            if id_ not in seen:
                seen.add(id_)
                products.append({"sku": sku, "name": name, "quantity": Decimal(0), "revenue": ZERO2, "margin": ZERO2})

    def by(p) -> Decimal:
        return p[criterion if criterion in ("quantity", "margin") else "revenue"]

    products.sort(key=lambda p: (-by(p), -p["quantity"], (p["name"] or "").lower()))
    total = sum((by(p) for p in products), Decimal(0))
    counts = {"A": 0, "B": 0, "C": 0}
    values = {"A": Decimal(0), "B": Decimal(0), "C": Decimal(0)}
    # The last product with a value takes the rounding (the ones without sale stay at zero)
    last = max(len(products) - 1, 0)
    while last > 0 and by(products[last]) == 0:
        last -= 1
    cumulative = ZERO2
    rows = []
    for i, each in enumerate(products):
        value = by(each)
        if total == 0 or i > last:
            percent = ZERO2
        elif i == last:
            percent = Decimal("100.00") - cumulative
        else:
            percent = div_round(value * HUNDRED, total, 2)
        cumulative += percent
        if value == 0:
            abc = "C"
        elif i == 0 or cumulative <= limit_a:
            abc = "A"
        elif cumulative <= limit_b:
            abc = "B"
        else:
            abc = "C"
        counts[abc] += 1
        values[abc] += value
        row = {
            "rank": i + 1,
            "sku": each["sku"],
            "name": each["name"],
            "quantity": each["quantity"],
            "revenue": each["revenue"],
            "percent": percent,
            "cumulative": cumulative,
            "abcClass": abc,
        }
        if cost:
            row["margin"] = each["margin"]
        rows.append(row)
    notes = []
    if products:
        for abc in ("A", "B", "C"):
            noun = "produto" if counts[abc] == 1 else "produtos"
            items_share = share(Decimal(counts[abc]), Decimal(len(products)))
            notes.append(
                f"Classe {abc}: {counts[abc]} {noun} ({items_share} dos itens, {share(values[abc], total)} do valor)"
            )
    cols = columns("abc-curve")
    return Data(cols if cost else without(cols, "margin"), rows, notes)


GROUPINGS = {
    "day": ("dia", "Dia"),
    "product": ("produto", "Produto"),
    "category": ("categoria", "Categoria"),
    "seller": ("vendedor", "Vendedor"),
    "customer": ("cliente", "Cliente"),
    "payment_method": ("forma de pagamento", "Forma de pagamento"),
}


def sales_report(c: Context) -> Data:
    """The completed sales of the period aggregated by day, product, category, seller, customer
    or payment method, with quantity, total, cost and margin. Without sales.view_all, only the
    user's own sales"""
    registers, _, sales, *_ = models()
    group_by = c.string_or("groupBy", "day")
    name, title = GROUPINGS.get(group_by, GROUPINGS["day"])
    c.filter("Agrupamento", name)
    c.filter("Loja", c.name_of(registers.Store, "storeId"))
    cost = c.can(VIEW_COST) and group_by != "payment_method"
    lines: list[dict] = []
    if group_by in ("product", "category"):
        items = completed_sales(c, sales.SalesOrderItem.objects.of(c.tenant), "sales_order__")
        keys = (
            ("product_id", "product__sku", "product__name")
            if group_by == "product"
            else ("product__category_id", "product__category__name")
        )
        found = items.values(*keys).annotate(
            orders=Count("sales_order_id", distinct=True),
            sold=Sum("quantity"),
            total_sum=Sum(minus("total", "apportioned_discount")),
            spent=Sum(times("quantity", "unit_cost")),
        )
        for each in found:
            if group_by == "product":
                label = f"{each['product__sku']} — {each['product__name']}"
            else:
                label = each["product__category__name"] or "Sem categoria"
            lines.append(
                {
                    "label": label,
                    "count": each["orders"],
                    "quantity": each["sold"],
                    "total": round_to(each["total_sum"], 2),
                    "cost": round_to(each["spent"], 2),
                }
            )
    elif group_by == "payment_method":
        payments = completed_sales(c, sales.SalesOrderPayment.objects.of(c.tenant), "sales_order__")
        found = payments.values("payment_method_id", "payment_method__name").annotate(
            orders=Count("sales_order_id", distinct=True), total_sum=Sum("amount")
        )
        for each in found:
            lines.append(
                {
                    "label": each["payment_method__name"],
                    "count": each["orders"],
                    "quantity": None,
                    "total": dec(each["total_sum"]),
                    "cost": None,
                }
            )
    else:
        orders = completed_sales(c, sales.SalesOrder.objects.of(c.tenant)).values_list(
            "completed_at", "seller_id", "customer_name", "total", "total_cost"
        )
        index: dict = {}
        for at, seller, customer, total, spent in orders:
            when = at.astimezone(SAO_PAULO).date()
            key = {"seller": seller, "customer": customer}.get(group_by, when)
            line = index.get(key)
            if line is None:
                if group_by == "seller":
                    text = c.user_name(seller) if seller else "Sem vendedor"
                elif group_by == "customer":
                    text = customer or "Consumidor final"
                else:
                    text = day(when)
                line = {"label": text, "day": when, "count": 0, "quantity": None, "total": ZERO2, "cost": ZERO2}
                index[key] = line
                lines.append(line)
            line["count"] += 1
            line["total"] += dec(total)
            line["cost"] += dec(spent)
    if group_by == "day":
        lines.sort(key=lambda each: each["day"])
    else:
        lines.sort(key=lambda each: each["total"], reverse=True)
    rows = []
    for line in lines:
        row = {"label": line["label"], "count": line["count"], "quantity": line["quantity"], "total": line["total"]}
        if cost and line["cost"] is not None:
            margin = line["total"] - line["cost"]
            row["cost"] = line["cost"]
            row["margin"] = margin
            row["marginPercent"] = div_round(margin * HUNDRED, line["total"], 2) if line["total"] else None
        rows.append(row)
    cols = columns("sales")
    if not cost:
        cols = without(cols, "cost", "margin", "marginPercent")
    cols[0] = col("label", title)
    return Data(cols, rows)


def sales_orders(c: Context) -> Data:
    """Each sale issued in the period with its customer, seller, payment methods, discount and
    total. Without sales.view_all, only the user's own sales"""
    registers, _, sales, *_ = models()
    c.filter("Situação", enums.label("salesOrderStatus", c.string("status")))
    c.filter("Vendedor", c.user_name(c.uuid("sellerId")))
    c.filter("Cliente", c.name_of(registers.Partner, "customerId"))
    c.filter("Loja", c.name_of(registers.Store, "storeId"))
    seller = c.uuid("sellerId") if c.can(SALES_VIEW_ALL) else c.user_id
    query = sales.SalesOrder.objects.of(c.tenant).filter(
        issue_date__gte=c.date("dateFrom"), issue_date__lte=c.date("dateTo")
    )
    for value, attr in (
        (c.string("status"), "status"),
        (seller, "seller_id"),
        (c.uuid("customerId"), "customer_id"),
        (c.uuid("storeId"), "store_id"),
    ):
        if value is not None:
            query = query.filter(**{attr: value})
    orders = list(
        query.order_by("issue_date", "number").values_list(
            "id", "code", "issue_date", "customer_name", "seller_id", "status", "discount_amount", "total"
        )
    )
    methods: dict = {}
    if orders:
        payments = (
            sales.SalesOrderPayment.objects.of(c.tenant)
            .filter(sales_order_id__in=[o[0] for o in orders])
            .order_by("payment_method__sort_order")
            .values_list("sales_order_id", "payment_method__name")
        )
        for order, name in payments:
            names = methods.setdefault(order, [])
            if name not in names:
                names.append(name)
    rows = [
        {
            "code": code,
            "issueDate": issued,
            "customer": customer or "Consumidor final",
            "seller": c.user_name(seller_id),
            "status": enums.label("salesOrderStatus", status),
            "methods": ", ".join(methods.get(id_, [])),
            "discount": dec(discount),
            "total": dec(total),
        }
        for id_, code, issued, customer, seller_id, status, discount, total in orders
    ]
    return Data(columns("sales-orders"), rows)


def commissions(c: Context) -> Data:
    """Of the sellers, over the net items of their completed sales (the item's percentage, or
    the member's when the item has none); of the technicians, over the service items of the
    orders delivered, with the member's percentage. Without sales.view_all, only the user's
    own"""
    from accounts.models import Membership

    _, _, sales, _, _, services = models()
    person = c.uuid("userId") if c.can(SALES_VIEW_ALL) else c.user_id
    c.filter("Pessoa", c.user_name(c.uuid("userId")))
    percents = dict(Membership.objects.of(c.tenant).values_list("user_id", "commission_percent"))
    lines: list[dict] = []
    index: dict = {}

    def earned(role: str, user) -> dict:
        key = (role, user)
        if key not in index:
            index[key] = {
                "person": c.user_name(user),
                "role": role,
                "documents": set(),
                "base": Decimal(0),
                "commission": Decimal(0),
            }
            lines.append(index[key])
        return index[key]

    def add(line: dict, document, value: Decimal, percent: Decimal) -> None:
        line["documents"].add(document)
        line["base"] += value
        line["commission"] += round_to(value * percent / HUNDRED, 6)

    items = sales.SalesOrderItem.objects.of(c.tenant).filter(
        sales_order__status="completed",
        sales_order__seller_id__isnull=False,
        sales_order__completed_at__gte=c.start(),
        sales_order__completed_at__lt=c.end(),
    )
    if person is not None:
        items = items.filter(sales_order__seller_id=person)
    for seller, order, net, percent in items.annotate(net=minus("total", "apportioned_discount")).values_list(
        "sales_order__seller_id", "sales_order_id", "net", "commission_percent"
    ):
        if percent is None or percent <= 0:
            percent = percents.get(seller, Decimal(0))
        add(earned("Vendedor", seller), order, net, percent)
    worked = (
        services.ServiceOrderItem.objects.of(c.tenant)
        .filter(
            service_order__status="delivered",
            kind="service",
            service_order__delivered_at__gte=c.start(),
            service_order__delivered_at__lt=c.end(),
        )
        .annotate(worker=Coalesce("technician_id", "service_order__technician_id"))
        .filter(worker__isnull=False)
    )
    if person is not None:
        worked = worked.filter(worker=person)
    for technician, order, total in worked.values_list("worker", "service_order_id", "total"):
        add(earned("Técnico", technician), order, dec(total), percents.get(technician, Decimal(0)))
    lines.sort(key=lambda each: (each["person"], each["role"]))
    rows = []
    for line in lines:
        commission = round_to(line["commission"], 2)
        rows.append(
            {
                "person": line["person"],
                "role": line["role"],
                "documents": len(line["documents"]),
                "base": line["base"],
                "percent": div_round(commission * HUNDRED, line["base"], 2) if line["base"] else None,
                "commission": commission,
            }
        )
    return Data(columns("commissions"), rows)


def duration(seconds: int) -> str:
    hours = seconds // 3600
    if hours >= 24:
        return f"{hours // 24} d {hours % 24} h"
    return f"{hours} h {(seconds % 3600) // 60} min"


def service_orders(c: Context) -> Data:
    """The orders opened in the period by status, with their totals; the mean time from opening
    to completion and the revenue of the delivered ones. Without service_orders.view_all, only
    the technician's own orders"""
    *_, services = models()
    c.filter("Técnico", c.user_name(c.uuid("technicianId")))
    technician = c.uuid("technicianId") if c.can("service_orders.view_all") else c.user_id
    query = services.ServiceOrder.objects.of(c.tenant).filter(opened_at__gte=c.start(), opened_at__lt=c.end())
    if technician is not None:
        query = query.filter(technician_id=technician)
    counts: dict[str, int] = {}
    totals: dict[str, Decimal] = {}
    seconds = timed = delivered = 0
    revenue = ZERO2
    for status, total, opened, completed in query.values_list("status", "total", "opened_at", "completed_at"):
        total = dec(total)
        counts[status] = counts.get(status, 0) + 1
        totals[status] = totals.get(status, ZERO2) + total
        if opened is not None and completed is not None:
            seconds += int((completed - opened).total_seconds())
            timed += 1
        if status == "delivered":
            revenue += total
            delivered += 1
    rows = [
        {"status": enums.label("serviceOrderStatus", s), "count": counts[s], "total": totals[s]}
        for s in enums.values("serviceOrderStatus")
        if counts.get(s)
    ]
    notes = []
    if timed:
        noun = "OS concluída" if timed == 1 else "OS concluídas"
        notes.append(
            f"Tempo médio de atendimento (abertura à conclusão): {duration(seconds // timed)} em {timed} {noun}"
        )
    notes.append(f"Faturamento das entregues: {brl(revenue)} em {delivered} OS")
    return Data(columns("service-orders"), rows, notes)


STATUS_ORDER = {"open": 0, "partial": 1, "paid": 2}


def financial_titles(c: Context) -> Data:
    """The installments due in the period with partner, document, amount, paid and balance,
    grouped by status with their subtotals. The cancelled ones only when asked for"""
    registers, _, _, finance, *_ = models()
    kind, status = c.string("kind"), c.string("status")
    c.filter("Tipo", enums.label("financialTitleKind", kind))
    c.filter("Situação", enums.label("financialInstallmentStatus", status))
    c.filter("Parceiro", c.name_of(registers.Partner, "partnerId"))
    query = finance.FinancialInstallment.objects.of(c.tenant).filter(
        title__kind=kind, due_date__gte=c.date("dateFrom"), due_date__lte=c.date("dateTo")
    )
    query = query.filter(status=status) if status is not None else query.exclude(status="cancelled")
    if c.uuid("partnerId") is not None:
        query = query.filter(title__partner_id=c.uuid("partnerId"))
    found = query.values_list(
        "status",
        "due_date",
        "title__partner__name",
        "title__code",
        "installment_number",
        "installments_count",
        "title__document_number",
        "title__description",
        "amount",
        "paid_amount",
        "title__number",
    )
    ordered = sorted(found, key=lambda r: (STATUS_ORDER.get(r[0], 3), r[1], r[10], r[4]))
    rows = []
    for state, due, partner, code, n, count, document, description, value, paid, _ in ordered:
        value, paid = dec(value), dec(paid)
        rows.append(
            {
                "group": enums.label("financialInstallmentStatus", state),
                "dueDate": due,
                "partner": partner,
                "code": f"{code} {n}/{count}",
                "document": document,
                "description": description,
                "amount": value,
                "paid": paid,
                "remaining": ZERO2 if state == "cancelled" else value - paid,
            }
        )
    return Data(columns("financial-titles"), rows)


def signed_sum():
    """credit − debit of the transactions"""
    return Coalesce(Sum("amount", filter=Q(direction="credit")), Value(Decimal(0)), output_field=DECIMALS) - Coalesce(
        Sum("amount", filter=Q(direction="debit")), Value(Decimal(0)), output_field=DECIMALS
    )


def cash_flow(c: Context) -> Data:
    """Money in and out by day and the accumulated balance from the balance before the period.
    realized takes the transactions; projected adds, from today on, the balances of the open
    installments by their due dates. Without an account, the transfers between accounts are
    left out (they cancel each other)"""
    _, _, _, finance, *_ = models()
    account = c.uuid("accountId")
    projected = c.string_or("mode", "") == "projected"
    c.filter("Conta", c.name_of(finance.FinancialAccount, "accountId"))
    c.filter("Modo", "projetado" if projected else "realizado")
    start, end = c.date("dateFrom") or sao_paulo_today(), c.date("dateTo") or sao_paulo_today()
    accounts = finance.FinancialAccount.objects.of(c.tenant)
    transactions = finance.FinancialTransaction.objects.filter(tenant_id=c.tenant)
    if account is not None:
        accounts = accounts.filter(id=account)
        transactions = transactions.filter(account_id=account)
    else:
        transactions = transactions.exclude(kind="transfer")
    opening = dec(accounts.aggregate(total=Sum("opening_balance"))["total"])
    opening += dec(transactions.filter(transaction_date__lt=start).aggregate(total=signed_sum())["total"])
    days: dict[date, list[Decimal]] = {}

    def add(when: date, incoming: Decimal, outgoing: Decimal) -> None:
        flows = days.setdefault(when, [ZERO2, ZERO2])
        flows[0] += incoming
        flows[1] += outgoing

    period = (
        transactions.filter(transaction_date__gte=start, transaction_date__lte=end)
        .values("transaction_date")
        .annotate(
            incoming=Sum("amount", filter=Q(direction="credit")), outgoing=Sum("amount", filter=Q(direction="debit"))
        )
    )
    for each in period:
        add(each["transaction_date"], dec(each["incoming"]), dec(each["outgoing"]))
    today = sao_paulo_today()
    if projected and end >= today:
        first = max(start, today)
        open_ = (
            finance.FinancialInstallment.objects.of(c.tenant)
            .filter(status__in=("open", "partial"), due_date__gte=first, due_date__lte=end)
            .values("due_date", "title__kind")
            .annotate(left=Sum(minus("amount", "paid_amount")))
        )
        for each in open_:
            left = round_to(each["left"], 2)
            if each["title__kind"] == "receivable":
                add(each["due_date"], left, Decimal(0))
            else:
                add(each["due_date"], Decimal(0), left)
        c.filter("Previsto", "parcelas em aberto a partir de " + day(first))
    balance = opening
    rows = []
    for when in sorted(days):
        incoming, outgoing = days[when]
        net = incoming - outgoing
        balance += net
        rows.append({"date": when, "inflow": incoming, "outflow": outgoing, "net": net, "balance": balance})
    return Data(columns("cash-flow"), rows, ["Saldo inicial: " + brl(opening), "Saldo final: " + brl(balance)])


# The groups in the order of the statement, with their label
DRE_GROUPS = (
    ("gross_revenue", "Receita bruta"),
    ("deductions", "(−) Deduções"),
    ("cogs", "(−) Custo das mercadorias"),
    ("operating_expenses", "(−) Despesas operacionais"),
    ("financial_income", "(+) Receitas financeiras"),
    ("financial_expenses", "(−) Despesas financeiras"),
    ("other", "(±) Outras receitas e despesas"),
)


def percent_of(value: Decimal, gross: Decimal):
    return div_round(value * HUNDRED, gross, 2) if gross else None


def dre_line(label: str, value: Decimal, gross: Decimal) -> dict:
    return {"line": label, "amount": value, "percent": percent_of(value, gross)}


def dre(c: Context) -> Data:
    """The simplified income statement, by competence: the titles not cancelled whose
    competence (or issue) date is in the period, plus the transactions with a category that do
    not settle a title (manual ones, card fees), each by its category's dre_group. Expenses come
    negative; the percentages are over the gross revenue"""
    _, _, _, finance, *_ = models()
    month = c.date("month")
    start, end = c.date("dateFrom"), c.date("dateTo")
    if month is not None:
        following = date(month.year + month.month // 12, month.month % 12 + 1, 1)
        start, end = month, following - timedelta(days=1)
        c.filter("Mês", month.strftime("%m/%Y"))
    if start is None or end is None:
        raise problems.invalid("month", "Informe o mês ou o período (dateFrom e dateTo).")
    categories = (
        finance.FinancialCategory.objects.of(c.tenant)
        .filter(parent_id__isnull=False)
        .order_by("code")
        .values_list("id", "code", "name", "kind", "dre_group")
    )
    # The amount of each category, positive in its own sense (income in, expense out)
    amounts: dict = {}
    titles = (
        finance.FinancialTitle.objects.of(c.tenant)
        .exclude(status="cancelled")
        .annotate(competence=Coalesce("competence_date", "issue_date"))
        .filter(competence__gte=start, competence__lte=end)
        .values("category_id")
        .annotate(total=Sum("total_amount"))
    )
    for each in titles:
        amounts[each["category_id"]] = amounts.get(each["category_id"], Decimal(0)) + dec(each["total"])
    moves = (
        finance.FinancialTransaction.objects.filter(
            tenant_id=c.tenant, category_id__isnull=False, transaction_date__gte=start, transaction_date__lte=end
        )
        .exclude(kind="settlement")
        .exclude(reversal_of__kind="settlement")
        .values("category_id", "category__kind")
        .annotate(total=signed_sum())
    )
    for each in moves:
        signed = dec(each["total"])
        if each["category__kind"] != "income":
            signed = -signed
        amounts[each["category_id"]] = amounts.get(each["category_id"], Decimal(0)) + signed
    names = [g for g, _ in DRE_GROUPS]
    totals = {g: ZERO2 for g in names}
    lines: dict[str, list[dict]] = {g: [] for g in names}
    for id_, code, name, kind, group in categories:
        value = amounts.get(id_)
        if not value:
            continue
        group = group if group in names else "other"
        if kind != "income":
            value = -value
        totals[group] += value
        lines[group].append({"line": f"    {cell_text(code)} {name}", "amount": value})
    gross = totals["gross_revenue"]
    rows = []
    result = ZERO2
    for group, label in DRE_GROUPS:
        rows.append(dre_line(label, totals[group], gross))
        for each in lines[group]:
            each["percent"] = percent_of(each["amount"], gross)
            rows.append(each)
        result += totals[group]
        subtotal = {
            "deductions": "= Receita líquida",
            "cogs": "= Lucro bruto",
            "operating_expenses": "= Resultado operacional",
        }.get(group)
        if subtotal:
            rows.append(dre_line(subtotal, result, gross))
    rows.append(dre_line("= Resultado líquido", result, gross))
    return Data(columns("dre"), rows)


RANGES = ("days30", "days60", "days90", "over90")


def aging(c: Context) -> Data:
    """By partner, the balance of the installments past due today in the ranges 1–30, 31–60,
    61–90 and over 90 days"""
    _, _, _, finance, *_ = models()
    kind = c.string_or("kind", "receivable")
    today = sao_paulo_today()
    c.filter("Tipo", enums.label("financialTitleKind", kind))
    c.filter("Posição em", day(today))
    found = (
        finance.FinancialInstallment.objects.of(c.tenant)
        .filter(status__in=("open", "partial"), title__kind=kind, due_date__lt=today)
        .values_list("title__partner__name", "due_date", "amount", "paid_amount")
    )
    partners: list[dict] = []
    index: dict = {}
    for partner, due, value, paid in found:
        days = (today - due).days
        bucket = "days30" if days <= 30 else "days60" if days <= 60 else "days90" if days <= 90 else "over90"
        remaining = dec(value) - dec(paid)
        name = partner or "Sem parceiro"
        row = index.get(name)
        if row is None:
            row = {"partner": name, "total": ZERO2, **dict.fromkeys(RANGES, ZERO2)}
            index[name] = row
            partners.append(row)
        row[bucket] += remaining
        row["total"] += remaining
    partners.sort(key=lambda r: r["total"], reverse=True)
    return Data(columns("aging"), partners)


def cash_session(c: Context) -> Data:
    """The sales of a session by payment method, and the opening, withdrawals, supplies,
    expected, declared and difference. The operator of the session, or whoever has
    cash_sessions.read_all"""
    from core import resources
    from sales.cash import CASH_SESSION, summary_of

    session = resources.find(CASH_SESSION, c.tenant, c.uuid("sessionId"))
    if session is not None and not c.can(CASH_READ_ALL) and session.get("operatorId") != c.user_id:
        session = None
    if session is None:
        raise problems.not_found()
    summary, _, methods = summary_of(c.tenant, session)
    c.filter("Operador", c.user_name(session.get("operatorId")))
    c.filter("Aberto em", cell_text(session.get("openedAt")))
    closed = session.get("closedAt")
    c.filter("Fechado em", cell_text(closed) if closed is not None else "em aberto")
    rows = [{"method": m["name"], "amount": Decimal(m["amount"])} for m in methods]

    def amount_of(key: str) -> Decimal:
        return Decimal(summary[key])

    notes = [
        "Abertura: " + brl(amount_of("openingAmount")),
        "Vendas em dinheiro: " + brl(amount_of("cashSales")),
        "Suprimentos: " + brl(amount_of("supplies")),
        "Sangrias: " + brl(amount_of("withdrawals")),
        "Esperado em dinheiro: " + brl(amount_of("expected")),
    ]
    declared = session.get("closingAmountDeclared")
    if declared is not None:
        notes.append("Declarado: " + brl(declared))
        notes.append("Diferença: " + brl(session.get("difference") or ZERO2))
    return Data(columns("cash-session"), rows, notes)


CATALOG: list[Report] = [
    Report(
        "price-list",
        "Lista de preços",
        "Preços de venda e promocionais por categoria",
        "lista-de-precos",
        Access("products.read"),
        [
            col("sku", "SKU"),
            col("barcode", "Código de barras"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("salePrice", "Preço", MONEY),
            typed("promoPrice", "Promoção", MONEY),
            typed("available", "Disponível", QUANTITY),
            typed("cost", "Custo médio", MONEY),
            typed("margin", "Margem %", PERCENT),
        ],
        [
            of("categoryId", "Categoria", "uuid"),
            of("brandId", "Marca", "uuid"),
            choice("kind", "Tipo", "all", "product", "service", "all"),
            flag("activeOnly", "Somente ativos", True),
            flag("withStock", "Com estoque", False),
            of("storeId", "Loja (estoque)", "uuid"),
            flag("withCost", "Com custo", False),
            choice("orderBy", "Ordem", "name", "name", "sku", "category"),
        ],
        price_list,
        group="Categoria",
    ),
    Report(
        "stock-position",
        "Posição de estoque",
        "Físico, reservado e disponível por depósito",
        "posicao-de-estoque",
        Access("reports.stock"),
        [
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            col("warehouse", "Depósito"),
            typed("quantity", "Físico", QUANTITY),
            typed("reserved", "Reservado", QUANTITY),
            typed("available", "Disponível", QUANTITY),
            typed("minStock", "Mínimo", QUANTITY),
            col("location", "Localização"),
        ],
        [
            of("warehouseId", "Depósito", "uuid"),
            of("categoryId", "Categoria", "uuid"),
            flag("nonZero", "Sem saldo zero", True),
            flag("belowMin", "Abaixo do mínimo", False),
        ],
        stock_position,
        landscape=True,
    ),
    Report(
        "stock-valuation",
        "Valorização do estoque",
        "Estoque ao custo médio, por categoria",
        "valorizacao-do-estoque",
        Access("reports.stock", with_cost=True),
        [
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("quantity", "Quantidade", QUANTITY),
            typed("averageCost", "Custo médio", MONEY),
            money("total", "Total"),
        ],
        [of("warehouseId", "Depósito", "uuid"), of("categoryId", "Categoria", "uuid")],
        stock_valuation,
        group="Categoria",
    ),
    Report(
        "stock-movements",
        "Movimentação de estoque (kardex)",
        "Saldo inicial, movimentos e saldo final",
        "movimentacao-de-estoque",
        Access("reports.stock"),
        [
            typed("occurredAt", "Data", DATETIME),
            col("reason", "Motivo"),
            col("document", "Documento"),
            col("notes", "Observação"),
            typed("in", "Entrada", QUANTITY),
            typed("out", "Saída", QUANTITY),
            typed("balance", "Saldo", QUANTITY),
            typed("averageCost", "Custo médio", MONEY),
        ],
        [
            of("productId", "Produto", "uuid"),
            of("warehouseId", "Depósito", "uuid"),
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            enumerated("reason", "Motivo", False, "stockMovementReason"),
        ],
        stock_movements,
        landscape=True,
        group="Produto · depósito",
    ),
    Report(
        "low-stock",
        "Estoque baixo",
        "Abaixo do mínimo, com sugestão de compra",
        "estoque-baixo",
        Access("reports.stock"),
        [
            col("sku", "SKU"),
            col("name", "Produto"),
            col("unit", "Un."),
            typed("available", "Disponível", QUANTITY),
            typed("minStock", "Mínimo", QUANTITY),
            typed("maxStock", "Máximo", QUANTITY),
            typed("suggestion", "Comprar", QUANTITY),
        ],
        [of("warehouseId", "Depósito", "uuid")],
        low_stock,
    ),
    Report(
        "inventory-count-sheet",
        "Folha de contagem",
        "Itens do inventário para a contagem manual",
        "folha-de-contagem",
        Access("stock.inventory"),
        [
            col("sku", "SKU"),
            col("barcode", "Código de barras"),
            col("name", "Produto"),
            col("unit", "Un."),
            col("location", "Localização"),
            col("counted", "Contado"),
        ],
        [need("countId", "Inventário", "uuid")],
        count_sheet,
    ),
    Report(
        "abc-curve",
        "Curva ABC",
        "Produtos por faturamento, quantidade ou margem, nas classes A, B e C",
        "curva-abc",
        Access("reports.sales"),
        [
            typed("rank", "#", INTEGER),
            col("sku", "SKU"),
            col("name", "Produto"),
            summed("quantity", "Quantidade", QUANTITY),
            money("revenue", "Faturamento"),
            money("margin", "Margem"),
            typed("percent", "%", PERCENT),
            typed("cumulative", "% acumulado", PERCENT),
            col("abcClass", "Classe"),
        ],
        [
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            choice("criterion", "Critério", "revenue", "revenue", "quantity", "margin"),
            of("storeId", "Loja", "uuid"),
            of("categoryId", "Categoria", "uuid"),
            number("thresholdA", "Limite A (%)", "80"),
            number("thresholdB", "Limite B (%)", "95"),
            flag("includeZero", "Incluir sem venda", False),
        ],
        abc_curve,
        landscape=True,
    ),
    Report(
        "sales",
        "Vendas",
        "Vendas concluídas agregadas por dia, produto, vendedor e outros",
        "vendas",
        Access("reports.sales"),
        [
            col("label", "Descrição"),
            summed("count", "Vendas", INTEGER),
            typed("quantity", "Quantidade", QUANTITY),
            money("total", "Total"),
            money("cost", "Custo"),
            money("margin", "Margem"),
            typed("marginPercent", "Margem %", PERCENT),
        ],
        [
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            choice(
                "groupBy", "Agrupar por", "day", "day", "product", "category", "seller", "customer", "payment_method"
            ),
            of("storeId", "Loja", "uuid"),
        ],
        sales_report,
        landscape=True,
    ),
    Report(
        "sales-orders",
        "Vendas detalhadas",
        "Cada venda com cliente, vendedor e pagamentos",
        "vendas-detalhadas",
        Access("reports.sales"),
        [
            col("code", "Número"),
            typed("issueDate", "Data", DATE),
            col("customer", "Cliente"),
            col("seller", "Vendedor"),
            col("status", "Situação"),
            col("methods", "Pagamento"),
            money("discount", "Desconto"),
            money("total", "Total"),
        ],
        [
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            enumerated("status", "Situação", False, "salesOrderStatus"),
            of("sellerId", "Vendedor", "uuid"),
            of("customerId", "Cliente", "uuid"),
            of("storeId", "Loja", "uuid"),
        ],
        sales_orders,
        landscape=True,
    ),
    Report(
        "commissions",
        "Comissões",
        "Comissões de vendedores e técnicos no período",
        "comissoes",
        Access("reports.sales"),
        [
            col("person", "Nome"),
            col("role", "Função"),
            summed("documents", "Documentos", INTEGER),
            money("base", "Base"),
            typed("percent", "% médio", PERCENT),
            money("commission", "Comissão"),
        ],
        [need("dateFrom", "De", "date"), need("dateTo", "Até", "date"), of("userId", "Vendedor ou técnico", "uuid")],
        commissions,
    ),
    Report(
        "service-orders",
        "Ordens de serviço",
        "OS por situação, tempo médio e faturamento",
        "ordens-de-servico",
        Access("reports.sales"),
        [col("status", "Situação"), summed("count", "Quantidade", INTEGER), money("total", "Valor")],
        [need("dateFrom", "De", "date"), need("dateTo", "Até", "date"), of("technicianId", "Técnico", "uuid")],
        service_orders,
    ),
    Report(
        "financial-titles",
        "Contas a pagar e receber",
        "Parcelas por vencimento, com totais por situação",
        "contas",
        Access("reports.financial"),
        [
            typed("dueDate", "Vencimento", DATE),
            col("partner", "Parceiro"),
            col("code", "Título"),
            col("document", "Documento"),
            col("description", "Descrição"),
            money("amount", "Valor"),
            money("paid", "Pago"),
            money("remaining", "Saldo"),
        ],
        [
            listed("kind", "Tipo", True, "receivable", "payable"),
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            listed("status", "Situação", False, "open", "partial", "paid", "cancelled"),
            of("partnerId", "Parceiro", "uuid"),
        ],
        financial_titles,
        landscape=True,
        group="Situação",
    ),
    Report(
        "cash-flow",
        "Fluxo de caixa",
        "Entradas, saídas e saldo por dia",
        "fluxo-de-caixa",
        Access("reports.financial"),
        [
            typed("date", "Data", DATE),
            money("inflow", "Entradas"),
            money("outflow", "Saídas"),
            money("net", "Resultado"),
            typed("balance", "Saldo", MONEY),
        ],
        [
            need("dateFrom", "De", "date"),
            need("dateTo", "Até", "date"),
            of("accountId", "Conta", "uuid"),
            choice("mode", "Modo", "realized", "realized", "projected"),
        ],
        cash_flow,
    ),
    Report(
        "dre",
        "DRE simplificado",
        "Demonstração do resultado por competência",
        "dre",
        Access("reports.financial"),
        [col("line", "Conta"), typed("amount", "Valor", MONEY), typed("percent", "% da receita", PERCENT)],
        [of("month", "Mês", "month"), of("dateFrom", "De", "date"), of("dateTo", "Até", "date")],
        dre,
    ),
    Report(
        "aging",
        "Vencidos por faixa",
        "Saldo vencido por parceiro, por dias de atraso",
        "vencidos-por-faixa",
        Access("reports.financial"),
        [
            col("partner", "Parceiro"),
            money("days30", "1–30 dias"),
            money("days60", "31–60 dias"),
            money("days90", "61–90 dias"),
            money("over90", "Mais de 90"),
            money("total", "Total"),
        ],
        [listed("kind", "Tipo", True, "receivable", "payable")],
        aging,
    ),
    Report(
        "cash-session",
        "Fechamento de caixa",
        "Vendas por forma de pagamento e conferência do dinheiro",
        "fechamento-de-caixa",
        Access(cash_session=True),
        [col("method", "Forma de pagamento"), money("amount", "Valor")],
        [need("sessionId", "Sessão de caixa", "uuid")],
        cash_session,
    ),
]

BY_ID = {r.id: r for r in CATALOG}
