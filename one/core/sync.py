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
entities need and the ones that hide parts of them, the profile): when it changes, a cursor made
for the old one answers 410 sync_reset and the client loads everything again.

The profile mobile (?profile=mobile, docs/13 §3.2) keeps less, for a phone: only the caller's own
sales of the last 30 days (even with sales.view_all), the open service orders that are theirs and
theirs of the last 30 days, and only the open cash sessions.

The devices of the offline clients (docs/13 §3.1) are below too: each install of the mobile (and
later of the desktop) registers itself with an id of its own and gets a short number of the
company, which goes in its provisional codes (M014-000031). On every sync it tells how many items
wait in its queue, so the closing of a cash session warns about the sales still on a phone. A
device revoked by its user (or by who edits the users) answers 401 device_revoked from then on, and
the app erases what it keeps.

    PUT    /v1/sync/devices/{id}   register or refresh (201 the first time, 200 after)
    GET    /v1/sync/devices        the caller's devices (?userId= another's, with users.read)
    DELETE /v1/sync/devices/{id}   revoke (the caller's, or another's with users.update)

The id of a device is its primary key alone, as the other ids made by a client (docs/12 §3.4): the
same id in another company is a conflict, not another device.
"""

from __future__ import annotations

import base64
import hashlib
import json
from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime, timedelta
from uuid import UUID

from django.db import connection, transaction
from django.db.models import Max, Q
from django.urls import path
from django.utils import timezone

from core import access, audit, problems
from core.http import body_of, no_content, ok, origin_of, required
from core.http import created as created_response
from core.ids import parse_uuid, path_id
from core.json import instant, scaled
from core.models import AuditEntry, RevType
from core.resources import View, from_instance, load_children, owner_filter, present_all
from core.spec import NOT_NULL, Errors, Kind, Spec, check, max_len, pattern, typed
from core.text import sao_paulo_today

# What a client takes per call by default and at most
DEFAULT_LIMIT, MAX_LIMIT = 500, 1000
# Rows newer than this wait for the next call (a transaction may still be committing); the tests
# set it to 0, so what they wrote is answered at once
SETTLE = timedelta(seconds=5)
# Sales and service orders older than this stay on the server
WINDOW = 90
# The same of the profile mobile
MOBILE_WINDOW = 30
CURSOR_VERSION = 1
# What hides part of a record (the costs) or widens what is seen: changing it reloads
SCOPE_PERMISSIONS = ("products.view_cost", "sales.view_all", "service_orders.view_all")


@dataclass
class Session:
    caller: object
    tenant: str
    stores: list[UUID]
    # The profile mobile
    mobile: bool = False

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
    from services import questions as service_order_questions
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
        q = s.store_in(q, "store_id").filter(operator_id=s.caller.user_id)
        if s.mobile:
            return q.filter(status="open")
        since = timezone.now() - timedelta(days=WINDOW)
        return q.filter(Q(status="open") | Q(opened_at__gte=since))

    def sales(s, q):
        if s.mobile:
            q = s.store_in(q, "store_id").filter(seller_id=s.caller.user_id)
            return q.filter(issue_date__gte=sao_paulo_today() - timedelta(days=MOBILE_WINDOW))
        return own(orders.ORDER)(s, q).filter(issue_date__gte=sao_paulo_today() - timedelta(days=WINDOW))

    def services(s, q):
        days = WINDOW
        if s.mobile:
            q = s.store_in(q, "store_id").filter(Q(technician_id=s.caller.user_id) | Q(attendant_id=s.caller.user_id))
            days = MOBILE_WINDOW
        else:
            q = own(service_orders.ORDER)(s, q)
        since = timezone.now() - timedelta(days=days)
        return q.filter(~Q(status__in=("delivered", "cancelled")) | Q(opened_at__gte=since))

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
        # The questionnaire of the opening of the orders
        of("service_order_question", service_order_questions.QUESTION, all_),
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


def scope_of(caller, stores: list[UUID], mobile: bool = False) -> str:
    """The hash of what the caller sees"""
    h = hashlib.sha256()
    if mobile:
        h.update(b"mobile|")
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
    """O que mudou desde o cursor (os apps desktop e mobile, offline). Cada linha como o GET do
    recurso a responde; as excluídas com op delete. Sem since, a carga inicial. Com more, chame de
    novo com o cursor. 410 sync_reset: o escopo mudou (lojas, permissões, perfil) ou o cursor é de
    outra versão; carregue tudo de novo. O perfil mobile (profile=mobile; padrão desktop) guarda
    menos: só as vendas do usuário dos últimos 30 dias, as OS abertas dele e as dele dos últimos 30
    dias e só os caixas abertos. Com deviceId, um aparelho desconectado recebe 401 device_revoked e
    o de outro usuário 409 device_conflict."""

    openapi_response = "SyncChanges"

    def get(self, request):
        caller = access.authenticate(request)
        tenant = caller.company()
        caller.require("products.read")
        o = origin_of(request)
        check_device(caller, tenant, o.param("deviceId"))
        mobile = False
        profile = o.param("profile")
        if profile is not None:
            if profile not in ("desktop", "mobile"):
                raise problems.invalid("profile", "Informe desktop ou mobile.")
            mobile = profile == "mobile"
        limit = DEFAULT_LIMIT
        text = o.param("limit")
        if text is not None:
            try:
                limit = int(text)
            except ValueError:
                limit = 0
            if not 1 <= limit <= MAX_LIMIT:
                raise problems.invalid("limit", "Informe um limite de 1 a 1000.")
        s = Session(caller, tenant, list(caller.access.store_ids), mobile)
        scope = scope_of(caller, s.stores, mobile)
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


# ---- the devices (docs/13 §3.1)

USERS_READ, USERS_UPDATE = "users.read", "users.update"
MAX_PENDING = 1_000_000


def device_revoked() -> problems.Problem:
    return problems.unauthorized("device_revoked", "Este aparelho foi desconectado: entre de novo.")


def device_conflict() -> problems.Problem:
    return problems.conflict("device_conflict", "Este aparelho está registrado para outro usuário.")


def device_json(d) -> dict:
    """The device as the API answers it: never its push token, only whether it has one"""
    return {
        "id": str(d.id),
        "userId": str(d.user_id),
        "number": d.number,
        "platform": d.platform,
        "name": d.name,
        "appVersion": d.app_version,
        "hasPushToken": bool(d.push_token),
        "pending": d.pending,
        "lastSeenAt": instant(d.last_seen_at),
        "revokedAt": instant(d.revoked_at) if d.revoked_at else None,
        "createdAt": instant(d.created_at),
    }


def check_device(caller, tenant: str, text: str | None) -> None:
    """A sync that names its device (deviceId) is refused once the device is revoked (401) or when
    it is another user's (409); an unknown one (of this company) is let through"""
    from core.models import SyncDevice

    if text is None:
        return
    id_ = parse_uuid(text)
    if id_ is None:
        raise problems.invalid("deviceId", "Informe um id válido.")
    found = SyncDevice.objects.of(tenant).filter(id=id_).values_list("user_id", "revoked_at").first()
    if found is None:
        return
    user, revoked_at = found
    if revoked_at is not None:
        raise device_revoked()
    if user != caller.user_id:
        raise device_conflict()


class Device(View):
    """GET um aparelho (o do usuário, ou o de outro com users.read).

    PUT registra o aparelho ou atualiza a fila dele: o id é do aparelho. Na primeira vez, 201 com
    o número curto (sequencial na empresa); depois, 200, com o mesmo número. A cada sincronização o
    aparelho informa pending (os itens da sua fila). pushToken ausente mantém o guardado; vazio o
    apaga. Desconectado: 401 device_revoked. De outro usuário (ou de outra empresa): 409
    device_conflict. DELETE desconecta o aparelho: o próprio, ou o de outro usuário com
    users.update; depois disso ele recebe 401 device_revoked e apaga o que guarda. Repetir responde
    204."""

    openapi_request = "SyncDeviceInput"
    openapi_response = "SyncDevice"

    def put(self, request, id):
        from core.models import SyncDevice

        caller = access.authenticate(request)
        id_ = path_id(id)
        body = required(body_of(request), "device")
        platform = typed(body, "platform", Kind.TEXT)
        name = typed(body, "name", Kind.TEXT)
        app_version = typed(body, "appVersion", Kind.TEXT)
        push_token = typed(body, "pushToken", Kind.TEXT)
        pending = typed(body, "pending", Kind.BIGINT)
        errs = Errors()
        check(errs, "platform", platform, [NOT_NULL, pattern("|".join(SyncDevice.PLATFORMS))])
        check(errs, "name", name, [max_len(100)])
        check(errs, "appVersion", app_version, [max_len(30)])
        check(errs, "pushToken", push_token, [max_len(255)])
        if pending is not None and not 0 <= pending <= MAX_PENDING:
            errs.add("pending", f"Informe de 0 a {MAX_PENDING}.")
        errs.check()
        tenant = caller.allow("products.read")
        now = audit.now()
        with transaction.atomic():
            d = SyncDevice.objects.select_for_update().filter(id=id_).first()
            created_ = d is None
            if created_:
                # The numbers of the company, one at a time
                with connection.cursor() as cursor:
                    cursor.execute("select pg_advisory_xact_lock(hashtext('sync_device:' || %s))", [tenant])
                number = SyncDevice.objects.of(tenant).aggregate(n=Max("number"))["n"] or 0
                d = SyncDevice(id=id_, tenant_id=tenant, user_id=caller.user_id, number=number + 1, created_at=now)
            elif d.tenant_id != tenant:
                # The id is the key alone: another company's device is not this one
                raise device_conflict()
            elif d.revoked_at is not None:
                raise device_revoked()
            elif d.user_id != caller.user_id:
                raise device_conflict()
            d.platform, d.name, d.app_version = platform, name, app_version
            # The push token is kept when not sent ("" clears it)
            if push_token is not None:
                d.push_token = push_token or None
            d.pending = pending or 0
            d.last_seen_at = now
            d.save(force_insert=created_)
        view = device_json(d)
        if created_:
            return created_response(view, origin_of(request).base + "/v1/sync/devices/" + str(id_))
        return ok(view)

    def get(self, request, id):
        """GET um aparelho: o do usuário, ou o de outro com users.read"""
        from core.models import SyncDevice

        caller = access.authenticate(request)
        id_ = path_id(id)
        d = SyncDevice.objects.of(caller.company()).filter(id=id_).first()
        if d is None or (d.user_id != caller.user_id and not caller.can(USERS_READ)):
            raise problems.not_found()
        return ok(device_json(d))

    def delete(self, request, id):
        from core.models import SyncDevice

        caller = access.authenticate(request)
        id_ = path_id(id)
        tenant = caller.company()
        with transaction.atomic():
            d = SyncDevice.objects.of(tenant).select_for_update().filter(id=id_).first()
            if d is None:
                raise problems.not_found()
            if d.user_id != caller.user_id:
                # Who does not see the users does not learn the device exists
                if not caller.can(USERS_READ):
                    raise problems.not_found()
                caller.require(USERS_UPDATE)
            if d.revoked_at is None:
                d.revoked_at, d.push_token = audit.now(), None
                d.save(update_fields=["revoked_at", "push_token"])
        return no_content()


class Devices(View):
    """Os aparelhos de um usuário, pelo número. Sem userId, os de quem chama; os de outro pedem
    users.read. Os desconectados vêm com revokedAt."""

    openapi_response = "SyncDevices"

    def get(self, request):
        from core.models import SyncDevice

        caller = access.authenticate(request)
        tenant = caller.company()
        user = caller.user_id
        text = origin_of(request).param("userId")
        if text is not None:
            user = parse_uuid(text)
            if user is None:
                raise problems.invalid("userId", "Informe um id válido.")
        if user != caller.user_id:
            caller.require(USERS_READ)
        rows = SyncDevice.objects.of(tenant).filter(user_id=user).order_by("number")
        return ok([device_json(d) for d in rows])


urlpatterns = [
    path("v1/sync/changes", Changes.as_view()),
    path("v1/sync/devices", Devices.as_view()),
    path("v1/sync/devices/<str:id>", Device.as_view()),
]
