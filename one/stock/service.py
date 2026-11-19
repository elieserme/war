"""
The only way the stock changes (docs/04 §11.2), as the Go API's stock/service.go: each line
becomes a movement and updates the balance of the product in the warehouse, locked (select for
update) until the commit of the caller's transaction, so concurrent documents never oversell.
Entries recompute the weighted average cost; exits take the current one and keep it. Products
that do not control stock (services) make no movement.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import UTC, datetime
from decimal import ROUND_HALF_UP, Decimal
from uuid import UUID

from core import problems, resources
from core.ids import new_id
from registers.catalog import plain
from registers.models import Product, Warehouse
from stock.models import StockBalance, StockMovement

# Until the company settings exist (docs/02 §11), negative stock is never allowed
ALLOW_NEGATIVE_STOCK = False

IN, OUT = "in", "out"
ZERO = Decimal(0)


def scale(value, places: int) -> Decimal:
    """The value with exactly these decimal places, rounded half away from zero"""
    return Decimal(value).quantize(Decimal(1).scaleb(-places), rounding=ROUND_HALF_UP)


def amount(value) -> Decimal:
    """The amount of a money field (django-money) or a decimal"""
    return getattr(value, "amount", value) if value is not None else ZERO


@dataclass
class Line:
    """A product and a quantity; unit_cost only for entries (None = the current average cost)"""

    product: UUID
    quantity: Decimal | None
    unit_cost: Decimal | None = None
    notes: str | None = None


@dataclass
class Source:
    """What made the movements: the reason, the document (type and id) and, for a reversal, the
    movement undone"""

    reason: str
    source_type: str | None = None
    source_id: UUID | None = None
    reversal_of: UUID | None = None


def source_of(reason: str, source_type: str, id_) -> Source:
    return Source(reason, source_type, id_)


@dataclass
class Moved:
    id: UUID
    unit_cost: Decimal


@dataclass
class ProductInfo:
    id: UUID
    sku: str
    kind: str
    controls_stock: bool
    cost_price: Decimal

    @property
    def stocked(self) -> bool:
        return self.controls_stock and self.kind != "service"


@dataclass
class Balance:
    row: StockBalance
    quantity: Decimal = ZERO
    reserved: Decimal = ZERO
    average_cost: Decimal = ZERO
    changed: bool = field(default=False)

    @property
    def available(self) -> Decimal:
        return self.quantity - self.reserved


def products(tx, ids) -> dict[UUID, ProductInfo]:
    """The products with these ids, by id; the ones that do not exist are absent"""
    ids = list(set(ids))
    if not ids:
        return {}
    rows = (
        Product.objects.of(tx.tenant)
        .filter(id__in=ids)
        .values_list("id", "sku", "kind", "controls_stock", "cost_price")
    )
    return {r[0]: ProductInfo(r[0], r[1], r[2], r[3], amount(r[4])) for r in rows}


def product(tx, id_) -> ProductInfo | None:
    return products(tx, [id_]).get(id_)


def require_warehouse(tx, id_, field_name: str) -> None:
    """422 on the field unless the warehouse exists and is active"""
    active = (
        Warehouse.objects.of(tx.tenant).filter(id=id_).values_list("active", flat=True).first()
        if id_ is not None
        else None
    )
    if active is None:
        raise problems.invalid(field_name, "Depósito não encontrado.")
    if not active:
        raise problems.invalid(field_name, "O depósito está inativo.")


def lock_balances(tx, product_ids, warehouse) -> dict[UUID, Balance]:
    """The balances of the products in the warehouse, by product: the missing rows created, then
    all of them locked until the commit, in product order, so two documents never wait for each
    other"""
    ids = sorted(set(product_ids), key=lambda u: u.bytes)
    if not ids:
        return {}
    StockBalance.objects.bulk_create(
        [
            StockBalance(id=new_id(), tenant_id=tx.tenant, product_id=p, warehouse_id=warehouse, updated_at=tx.now)
            for p in ids
        ],
        ignore_conflicts=True,
    )
    rows = (
        StockBalance.objects.of(tx.tenant)
        .filter(warehouse_id=warehouse, product_id__in=ids)
        .order_by("product_id")
        .select_for_update()
    )
    return {r.product_id: Balance(r, r.quantity, r.reserved_quantity, amount(r.average_cost)) for r in rows}


def lock_balance(tx, product_id, warehouse) -> Balance:
    return lock_balances(tx, [product_id], warehouse)[product_id]


def insufficient(shortages: dict[str, list[str]]) -> problems.Problem:
    problem = problems.conflict("insufficient_stock", "Um ou mais itens não têm saldo disponível.")
    problem.title = "Estoque insuficiente"
    problem.errors = shortages
    return problem


def shortage(info: ProductInfo, balance: Balance, quantity: Decimal) -> str:
    return f"{info.sku}: disponível {plain(balance.available)}, necessário {plain(quantity)}."


def product_order(lines: list[Line]) -> list[int]:
    return sorted(range(len(lines)), key=lambda i: lines[i].product.bytes)


def move_lines(tx, warehouse, direction: str, source: Source, lines: list[Line], allow_negative=False):
    """Moves the lines in or out of the warehouse. An exit larger than the available quantity is a
    409 insufficient_stock listing every short line (items[i]), unless allow_negative (inventory).
    Answers the movements made, in the order of the lines (None for lines without stock control)."""
    moved: list[Moved | None] = [None] * len(lines)
    known = products(tx, [line.product for line in lines])
    order = product_order(lines)
    stocked = []
    for i in order:
        line = lines[i]
        info = known.get(line.product)
        if info is None:
            raise problems.invalid(f"items[{i}].productId", "Produto não encontrado.")
        if not info.stocked:
            continue
        if line.quantity is None or line.quantity <= 0:
            raise problems.invalid(f"items[{i}].quantity", "A quantidade deve ser maior que zero.")
        stocked.append(info.id)
    balances = lock_balances(tx, stocked, warehouse)
    shortages: dict[str, list[str]] = {}
    movements = []
    # The average cost the product falls back to: of its last entry
    entries: dict[UUID, Decimal] = {}
    for i in order:
        line = lines[i]
        info = known[line.product]
        if not info.stocked:
            continue
        balance = balances[info.id]
        if direction == OUT and not (allow_negative or ALLOW_NEGATIVE_STOCK) and balance.available < line.quantity:
            shortages[f"items[{i}]"] = [shortage(info, balance, line.quantity)]
            continue
        movement = apply(tx, info, balance, direction, source, line)
        movements.append(movement)
        moved[i] = Moved(movement.id, amount(movement.unit_cost))
        if direction == IN:
            entries[info.id] = balance.average_cost
    if shortages:
        raise insufficient(shortages)
    StockMovement.objects.bulk_create(movements)
    for balance in balances.values():
        if balance.changed:
            row = balance.row
            row.quantity, row.average_cost = balance.quantity, balance.average_cost
            row.last_movement_at = row.updated_at = tx.now
            row.save(update_fields=["quantity", "average_cost", "last_movement_at", "updated_at"])
    update_average_costs(tx, entries)
    return moved


def apply(tx, info: ProductInfo, balance: Balance, direction: str, source: Source, line: Line) -> StockMovement:
    """Moves one line on its locked balance (in memory) and makes the movement. An entry changes
    the average cost by the weighted average of what was there and what comes in: 10 units at 5.00
    and 30 more at 7.00 make 40 at (10*5 + 30*7) / 40 = 6.50; an exit takes the current average as
    its cost and leaves it. Quantities and costs keep 4 places, the total of a movement 2."""
    quantity = scale(line.quantity, 4)
    if direction == IN:
        unit_cost = scale(line.unit_cost if line.unit_cost is not None else balance.average_cost, 4)
        # A balance at or below zero starts over from the entry cost
        if balance.quantity <= 0:
            balance.average_cost = unit_cost
        else:
            total = balance.quantity * balance.average_cost + quantity * unit_cost
            balance.average_cost = scale(total / (balance.quantity + quantity), 4)
        balance.quantity += quantity
    else:
        unit_cost = balance.average_cost
        balance.quantity -= quantity
    balance.changed = True
    notes = (line.notes or "").strip() or None
    # occurred_at after the lock of the balance: documents that waited for each other go into the
    # history in the order they changed it, so the balanceAfter of the kardex follow one another
    return StockMovement(
        id=new_id(),
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        product_id=info.id,
        warehouse_id=balance.row.warehouse_id,
        direction=direction,
        reason=source.reason,
        quantity=quantity,
        unit_cost=unit_cost,
        total_cost=scale(quantity * unit_cost, 2),
        balance_after=balance.quantity,
        average_cost_after=balance.average_cost,
        source_type=source.source_type,
        source_id=source.source_id,
        reversal_of_id=source.reversal_of,
        notes=notes,
        occurred_at=datetime.now(UTC),
    )


def update_average_costs(tx, fallbacks: dict[UUID, Decimal]) -> None:
    """product.averageCost: the average of the warehouses with stock, weighted by quantity (the
    fallback when none has stock), written through the records so the products keep their history"""
    if not fallbacks:
        return
    from registers.products import PRODUCT

    averages = dict(fallbacks)
    sums: dict[UUID, list[Decimal]] = {}
    rows = StockBalance.objects.of(tx.tenant).filter(product_id__in=list(fallbacks), quantity__gt=0)
    for product_id, quantity, average in rows.values_list("product_id", "quantity", "average_cost"):
        acc = sums.setdefault(product_id, [ZERO, ZERO])
        acc[0] += quantity * amount(average)
        acc[1] += quantity
    for product_id, (value, quantity) in sums.items():
        if quantity:
            averages[product_id] = scale(value / quantity, 4)
    for id_ in sorted(fallbacks, key=lambda u: u.bytes):
        record = resources.find(PRODUCT, tx.tenant, id_, lock=True)
        if record is None:
            continue
        changed = record.clone()
        changed.set("averageCost", averages[id_])
        resources.write(tx, record, changed)


def _lock_stocked(tx, warehouse, lines: list[Line]):
    known = {k: v for k, v in products(tx, [line.product for line in lines]).items() if v.stocked}
    return known, lock_balances(tx, list(known), warehouse)


def _set_reserved(balances: dict[UUID, Balance], now) -> None:
    for balance in balances.values():
        balance.row.reserved_quantity = balance.reserved
        balance.row.updated_at = now
        balance.row.save(update_fields=["reserved_quantity", "updated_at"])


def reserve(tx, warehouse, lines: list[Line]) -> None:
    """Reserves the lines for a confirmed sale (docs/04 §11.3): the reserved quantity grows, and the
    available quantity must cover it (409 insufficient_stock)"""
    known, balances = _lock_stocked(tx, warehouse, lines)
    shortages = {}
    for i in product_order(lines):
        line = lines[i]
        info = known.get(line.product)
        if info is None:
            continue
        balance = balances[info.id]
        quantity = line.quantity or ZERO
        if not ALLOW_NEGATIVE_STOCK and balance.available < quantity:
            shortages[f"items[{i}]"] = [shortage(info, balance, quantity)]
            continue
        balance.reserved += quantity
    if shortages:
        raise insufficient(shortages)
    _set_reserved(balances, tx.now)


def release(tx, warehouse, lines: list[Line]) -> None:
    """Undoes reserve (the sale was completed, changed or cancelled)"""
    known, balances = _lock_stocked(tx, warehouse, lines)
    for i in product_order(lines):
        info = known.get(lines[i].product)
        if info is None:
            continue
        balance = balances[info.id]
        balance.reserved = max(balance.reserved - (lines[i].quantity or ZERO), ZERO)
    _set_reserved(balances, tx.now)


def has_stock(tenant: str, warehouse) -> bool:
    """The warehouse still has a balance"""
    return StockBalance.objects.of(tenant).filter(warehouse_id=warehouse).exclude(quantity=0).exists()
