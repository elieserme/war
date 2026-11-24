"""
What an offline client (the desktop, docs/12 §3) keeps of the company, as the Go API's
internal/syncer: GET /v1/sync/changes answers the records that changed since a cursor, entity by
entity, each one as GET /{resource}/{id} answers it, and the ones deleted since.

The cursor is opaque to the client: base64 of the (updated_at, id) of the last row answered of each
entity, the last revision of the deletes it read, and the scope it was made for. Rows are read in
that order and only up to five seconds ago, so a transaction that wrote an older updated_at and
committed later is still read: a row may come twice, which the client takes as an upsert. A delete
comes from the history (AuditEntry, rev_type 2), the one place every delete of a record is written;
a record deleted and then restored is not answered as deleted.

The scope is a hash of what the caller sees (the stores of their membership, the permissions the
entities need and the ones that hide parts of them): when it changes, a cursor made for the old one
answers 410 sync_reset and the client loads everything again.
"""

from __future__ import annotations

import base64
import hashlib
import json
from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime, timedelta
from uuid import UUID

from django.db.models import Q
from django.urls import path
from django.utils import timezone

from core import access, problems
from core.http import ok, origin_of
from core.json import instant, scaled
from core.models import AuditEntry, RevType
from core.resources import View, from_instance, load_children, owner_filter, present_all
from core.spec import Spec
from core.text import sao_paulo_today

# What a client takes per call by default and at most
DEFAULT_LIMIT, MAX_LIMIT = 500, 1000
# Rows newer than this wait for the next call (a transaction may still be committing); the tests
# set it to 0, so what they wrote is answered at once
SETTLE = timedelta(seconds=5)
# Sales and service orders older than this stay on the server
WINDOW = 90
CURSOR_VERSION = 1
# What hides part of a record (the costs) or widens what is seen: changing it reloads
SCOPE_PERMISSIONS = ("products.view_cost", "sales.view_all", "service_orders.view_all")


@dataclass
class Session:
    caller: object
    tenant: str
    stores: list[UUID]

    def store_in(self, queryset, attr: str):
        return queryset.filter(**{f"{attr}__in": self.stores}) if self.stores else queryset


@dataclass
class Entity:
    name: str
    spec: Spec | None
    permission: str
    model: object
    # The conditions of the scope on the queryset of the model
    scope: Callable


def _entities() -> list[Entity]:
    from registers import catalog, partners, products, specs
    from sales import cash, orders
    from services import orders as service_orders
    from stock.models import StockBalance

    def of(name, spec, scope, permission=""):
        return Entity(name, spec, permission or spec.action("read"), spec.model, scope)

    def own(spec):
        return lambda s, q: owner_filter(spec, s.caller, s.store_in(q, "store_id"))

    def all_(s, q):
        return q

    def balances(s, q):
        return s.store_in(q, "warehouse__store_id")

    def cash_sessions(s, q):
        since = timezone.now() - timedelta(days=WINDOW)
        return (
            s.store_in(q, "store_id")
            .filter(operator_id=s.caller.user_id)
            .filter(Q(status="open") | Q(opened_at__gte=since))
        )

    def sales(s, q):
        return own(orders.ORDER)(s, q).filter(issue_date__gte=sao_paulo_today() - timedelta(days=WINDOW))

    def services(s, q):
        since = timezone.now() - timedelta(days=WINDOW)
        return own(service_orders.ORDER)(s, q).filter(
            ~Q(status__in=("delivered", "cancelled")) | Q(opened_at__gte=since)
        )

    # The order is the one of the references: a store before its warehouses, a product before its
    # balances, a customer before their sales
    return [
        of("store", specs.STORE, lambda s, q: s.store_in(q, "id")),
        of("warehouse", specs.WAREHOUSE, lambda s, q: s.store_in(q, "store_id")),
        of("category", catalog.CATEGORY, all_),
        of("unit", specs.UNIT, all_),
        of("brand", specs.BRAND, all_),
        of("payment_method", catalog.PAYMENT_METHOD, all_),
        of("payment_term", catalog.PAYMENT_TERM, all_),
        of("product", products.PRODUCT, all_),
        Entity("stock_balance", None, "stock.read", StockBalance, balances),
        of("partner", partners.PARTNER, lambda s, q: q.filter(is_customer=True)),
        of("cash_session", cash.CASH_SESSION, cash_sessions, "cash_sessions.open"),
        of("sales_order", orders.ORDER, sales),
        of("service_order", service_orders.ORDER, services),
    ]


_cache: list[Entity] = []


def entities() -> list[Entity]:
    if not _cache:
        _cache.extend(_entities())
    return _cache


def scope_of(caller, stores: list[UUID]) -> str:
    """The hash of what the caller sees"""
    h = hashlib.sha256()
    h.update((",".join(sorted(str(s) for s in stores)) + "|").encode())
    for e in entities():
        if caller.can(e.permission):
            h.update((e.name + ",").encode())
    h.update(b"|")
    for p in SCOPE_PERMISSIONS:
        if caller.can(p):
            h.update((p + ",").encode())
    return h.hexdigest()[:16]


def _reset() -> problems.Problem:
    return problems.Problem(
        410,
        "sync_reset",
        "Recarregue os dados",
        "Os dados guardados mudaram de escopo ou estão velhos demais: carregue tudo de novo.",
    )


def decode(text: str | None, scope: str) -> dict:
    cursor = {"v": CURSOR_VERSION, "s": scope, "e": {}, "d": 0}
    if not text:
        return cursor
    try:
        read = json.loads(base64.urlsafe_b64decode(text + "=" * (-len(text) % 4)))
        if not isinstance(read, dict):
            raise ValueError
    except ValueError, TypeError:
        raise problems.invalid("since", "Cursor inválido.") from None
    if read.get("v") != CURSOR_VERSION or read.get("s") != scope:
        raise _reset()
    read.setdefault("e", {})
    read.setdefault("d", 0)
    return read


def encode(cursor: dict) -> str:
    data = json.dumps(cursor, separators=(",", ":")).encode()
    return base64.urlsafe_b64encode(data).decode().rstrip("=")


def change(name: str, op: str, id_, data=None) -> dict:
    out = {"entity": name, "op": op, "id": str(id_)}
    if data is not None:
        out["data"] = data
    return out


def upserts(s: Session, e: Entity, cursor: dict, horizon: datetime, limit: int):
    """The rows of an entity after its position, up to limit (full: there are more)"""
    queryset = e.scope(s, e.model.objects.of(s.tenant)).filter(updated_at__lte=horizon)
    at = cursor["e"].get(e.name)
    if at is not None:
        when, last_id = datetime.fromisoformat(at["t"]), UUID(at["i"])
        queryset = queryset.filter(Q(updated_at__gt=when) | Q(updated_at=when, id__gt=last_id))
    rows = list(queryset.order_by("updated_at", "id").values_list("id", "updated_at")[: limit + 1])
    full = len(rows) > limit
    rows = rows[:limit]
    if not rows:
        return [], False
    ids = [r[0] for r in rows]
    views = present(s, e, ids)
    cursor["e"][e.name] = {"t": rows[-1][1].isoformat(), "i": str(rows[-1][0])}
    return [change(e.name, "upsert", i, views[i]) for i in ids if i in views], full


def present(s: Session, e: Entity, ids: list[UUID]) -> dict:
    """The rows by id, as their GET answers them"""
    if e.spec is None:
        return balances(s, ids)
    records = [from_instance(e.spec, i) for i in e.model.objects.of(s.tenant).filter(id__in=ids)]
    load_children(e.spec, s.tenant, records)
    e.spec.hooks.load(records)
    return {r.id: view for r, view in zip(records, present_all(s.caller, records), strict=True)}


def balances(s: Session, ids: list[UUID]) -> dict:
    """A stock balance as GET /v1/stock/balances lists it, with its id"""
    from stock.models import StockBalance

    with_cost = s.caller.can("products.view_cost")
    out = {}
    for b in StockBalance.objects.of(s.tenant).filter(id__in=ids).select_related("warehouse"):
        out[b.id] = {
            "id": str(b.id),
            "productId": str(b.product_id),
            "warehouseId": str(b.warehouse_id),
            "storeId": str(b.warehouse.store_id),
            "quantity": scaled(b.quantity, 4),
            "reserved": scaled(b.reserved_quantity, 4),
            "available": scaled(b.quantity - b.reserved_quantity, 4),
            "averageCost": scaled(b.average_cost, 4) if with_cost else None,
            "lastMovementAt": instant(b.last_movement_at) if b.last_movement_at else None,
        }
    return out


def deletes(s: Session, cursor: dict, horizon: datetime, limit: int):
    """The deletes of the history after the cursor, up to limit (full: there are more)"""
    kinds = {e.spec.entity: e for e in entities() if e.spec is not None and s.caller.can(e.permission)}
    rows = (
        AuditEntry.objects.filter(
            tenant_id=s.tenant, rev_type=RevType.DELETE, revision_id__gt=cursor["d"], entity__in=list(kinds)
        )
        .order_by("revision_id")
        .values_list("revision_id", "entity", "object_id", "revision__date_created")[: limit + 1]
    )
    found, full = [], False
    for revision, kind, object_id, created in rows:
        # Not yet: the ones after it wait as well, in the order of the history
        if created > horizon:
            break
        if len(found) == limit:
            full = True
            break
        found.append((revision, kinds[kind], object_id))
    if not found:
        return [], False
    # A record restored after its delete is there again: not a delete
    alive = set()
    by_model: dict = {}
    for _, e, object_id in found:
        by_model.setdefault(e.model, []).append(object_id)
    for model, ids in by_model.items():
        alive.update(model.objects.of(s.tenant).filter(id__in=ids).values_list("id", flat=True))
    cursor["d"] = found[-1][0]
    return [change(e.name, "delete", object_id) for _, e, object_id in found if object_id not in alive], full


class Changes(View):
    """O que mudou desde o cursor (o app desktop, offline). Cada linha como o GET do recurso a
    responde; as excluídas com op delete. Sem since, a carga inicial. Com more, chame de novo com o
    cursor. 410 sync_reset: o escopo mudou (lojas, permissões) ou o cursor é de outra versão;
    carregue tudo de novo."""

    openapi_response = "SyncChanges"

    def get(self, request):
        caller = access.authenticate(request)
        tenant = caller.company()
        caller.require("products.read")
        o = origin_of(request)
        limit = DEFAULT_LIMIT
        text = o.param("limit")
        if text is not None:
            try:
                limit = int(text)
            except ValueError:
                limit = 0
            if not 1 <= limit <= MAX_LIMIT:
                raise problems.invalid("limit", "Informe um limite de 1 a 1000.")
        s = Session(caller, tenant, list(caller.access.store_ids))
        scope = scope_of(caller, s.stores)
        cursor = decode(o.param("since"), scope)
        horizon = timezone.now() - SETTLE
        out, more, remaining = [], False, limit
        for e in entities():
            if not caller.can(e.permission):
                continue
            if remaining == 0:
                more = True
                break
            rows, full = upserts(s, e, cursor, horizon, remaining)
            out.extend(rows)
            remaining -= len(rows)
            more = more or full
        if remaining == 0:
            more = True
        else:
            rows, full = deletes(s, cursor, horizon, remaining)
            out.extend(rows)
            more = more or full
        return ok({"cursor": encode(cursor), "more": more, "scope": scope, "changes": out})


urlpatterns = [path("v1/sync/changes", Changes.as_view())]
