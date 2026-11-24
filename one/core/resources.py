"""
The generic CRUD of a record of the company (docs/02 §7.1, §8.1), from its Spec:

  GET    /v1/{p}                 list (filters, ?q=, sort, paging)       {p}.read
  POST   /v1/{p}                 create: 201 with Location               {p}.create
  GET    /v1/{p}/count           how many                                {p}.read
  GET    /v1/{p}/trash           the deleted, newest first               {p}.trash
  GET    /v1/{p}/{id}            one                                     {p}.read
  PUT    /v1/{p}/{id}            update (204), or create with the id     {p}.update / create
  DELETE /v1/{p}/{id}            204                                     {p}.delete
  GET    /v1/{p}/{id}/revisions  the history, oldest first               {p}.audit
  POST   /v1/{p}/{id}/restore    adds the deleted again (200)            {p}.trash

The body is checked (400, 422) before the permission (403), as Bean Validation ran first in the
Java API. Each write is one transaction with its revision; a constraint of the database answers
409 without a body. Children are kept with their record: a PUT updates those with an id,
creates those without one and deletes those missing.
"""

from __future__ import annotations

from collections import defaultdict
from uuid import UUID

from django.urls import path
from rest_framework.negotiation import BaseContentNegotiation
from rest_framework.utils.mediatypes import media_type_matches
from rest_framework.views import APIView

from core import access, audit, problems
from core.audit import Tx
from core.filters import Column, apply_filters, order_by
from core.http import body_of, created, no_content, ok, origin_of, page_response, paging
from core.ids import check_v7, is_v7, new_id, not_v7_message, path_id
from core.models import RevType
from core.spec import Errors, Kind, Record, Spec, check_record, read_record, record_from_snapshot


class AnyAccept(BaseContentNegotiation):
    """The API answers JSON whatever the Accept"""

    def select_parser(self, request, parsers):
        """Multipart for the uploads; any other body is read as JSON (body_of checks its type)"""
        kind = request.content_type or ""
        for parser in parsers:
            if media_type_matches(parser.media_type, kind):
                return parser
        return parsers[0] if parsers else None

    def select_renderer(self, request, renderers, format_suffix=None):
        return renderers[0], renderers[0].media_type


class View(APIView):
    """The base of the views of the API: no DRF authentication (core.access reads the token),
    the errors as problems"""

    authentication_classes = []
    permission_classes = []
    content_negotiation_class = AnyAccept


# ---- the records on the ORM


def columns_of(spec: Spec) -> list[Column]:
    columns = [Column("id", "id", Kind.UUID, False)]
    for f in spec.fields:
        columns.append(Column(f.name, f.model_attr, f.kind, not f.required_value))
    return columns + [
        Column("createdAt", "created_at", Kind.INSTANT),
        Column("createdBy", "created_by", Kind.UUID),
        Column("updatedAt", "updated_at", Kind.INSTANT),
        Column("updatedBy", "updated_by", Kind.UUID),
    ]


def from_instance(spec: Spec, instance) -> Record:
    record = Record(spec, instance.pk)
    for f in spec.fields:
        record.values[f.name] = None if f.virtual else f.from_model(instance)
    for child in spec.children:
        record.children[child.name] = []
    record.instance = instance
    return record


def _child_row(child, instance) -> dict:
    row = {"id": instance.pk}
    for f in child.fields:
        row[f.name] = f.from_model(instance)
    row["instance"] = instance
    return row


def load_children(spec: Spec, tenant: str, records: list[Record]) -> None:
    if not records or not spec.children:
        return
    by_id = {r.id: r for r in records}
    for child in spec.children:
        parent = f"{child.parent_attr}_id"
        rows = child.model.objects.of(tenant).filter(**{f"{parent}__in": list(by_id)}).order_by(*child.order)
        grouped = defaultdict(list)
        for instance in rows:
            grouped[getattr(instance, parent)].append(_child_row(child, instance))
        for id_, record in by_id.items():
            record.children[child.name] = grouped.get(id_, [])


def find(spec: Spec, tenant: str, id_: UUID, lock: bool = False) -> Record | None:
    query = spec.model.objects.of(tenant).filter(id=id_)
    if lock:
        query = query.select_for_update()
    instance = query.first()
    if instance is None:
        return None
    record = from_instance(spec, instance)
    load_children(spec, tenant, [record])
    spec.hooks.load([record])
    return record


def exists(spec: Spec, tenant: str, id_: UUID) -> bool:
    return spec.model.objects.of(tenant).filter(id=id_).exists()


def _assign(instance, fields, values: dict) -> None:
    for f in fields:
        if f.virtual:
            continue
        setattr(instance, f.model_attr, values.get(f.name))


def _rows(record: Record) -> list:
    """The model instances of a record and its children, for the reversion versions"""
    rows = [record.instance]
    for child in record.spec.children:
        rows += [row["instance"] for row in record.children.get(child.name, []) if row.get("instance")]
    return rows


def _insert_child(tx: Tx, child, parent_id: UUID, row: dict):
    instance = child.model(
        id=row.get("id") or new_id(),
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        updated_at=tx.now,
        updated_by=tx.actor,
        **{f"{child.parent_attr}_id": parent_id},
    )
    _assign(instance, child.fields, row)
    instance.save(force_insert=True)
    row["id"] = instance.pk
    row["instance"] = instance


def insert(tx: Tx, record: Record) -> None:
    """Adds the record and its children (new ids for those without one) and records the create"""
    spec = record.spec
    if record.id is None:
        record.id = new_id()
    instance = spec.model(
        id=record.id,
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        updated_at=tx.now,
        updated_by=tx.actor,
    )
    _assign(instance, spec.fields, record.values)
    spec.hooks.prepare(tx, record, instance)
    instance.save(force_insert=True)
    record.instance = instance
    spec.hooks.store(tx, record, None)
    for child in spec.children:
        for row in record.children.get(child.name, []):
            _insert_child(tx, child, record.id, row)
    tx.audit(spec.entity, record.id, RevType.CREATE, record.snapshot(), _rows(record))


def keep(existing: Record, record: Record) -> None:
    """Puts the fields the API keeps (read only, hidden, derived) of the stored record over the body"""
    record.id = existing.id
    record.instance = existing.instance
    for f in existing.spec.fields:
        if not f.from_body:
            record.values[f.name] = existing.values.get(f.name)
    for child in existing.spec.children:
        stored = {row["id"]: row for row in existing.children.get(child.name, [])}
        for row in record.children.get(child.name, []):
            found = stored.get(row.get("id"))
            if found is None:
                continue
            for f in child.fields:
                if not f.from_body:
                    row[f.name] = found.get(f.name)


def _same(fields, a: dict, b: dict) -> bool:
    return all(f.json(a.get(f.name)) == f.json(b.get(f.name)) for f in fields)


def write(tx: Tx, existing: Record, record: Record) -> None:
    """Stores the record over existing as it is; records the update when an audited value changed"""
    spec = record.spec
    record.id = existing.id
    instance = existing.instance
    record.instance = instance
    wrote = stamped = False
    if not _same(spec.fields, record.values, existing.values):
        _assign(instance, spec.fields, record.values)
        instance.updated_at, instance.updated_by = tx.now, tx.actor
        instance.save()
        wrote = stamped = True
        spec.hooks.store(tx, record, existing)
    for child in spec.children:
        stored = {row["id"]: row for row in existing.children.get(child.name, [])}
        kept = {row["id"] for row in record.children.get(child.name, []) if row.get("id")}
        removed = [id_ for id_ in stored if id_ not in kept]
        # Deletes, then updates, then inserts: a row that leaves (or changes) frees its unique
        # values before a new row takes them in the same PUT
        if removed:
            child.model.objects.of(tx.tenant).filter(id__in=removed).delete()
            wrote = True
        fresh = []
        for row in record.children.get(child.name, []):
            found = stored.get(row.get("id")) if row.get("id") else None
            if found is None:
                fresh.append(row)
                continue
            row["instance"] = found["instance"]
            if not _same(child.fields, found, row):
                _assign(found["instance"], child.fields, row)
                found["instance"].updated_at, found["instance"].updated_by = tx.now, tx.actor
                found["instance"].save()
                wrote = True
        for row in fresh:
            _insert_child(tx, child, record.id, row)
            wrote = True
    if wrote and not stamped:
        # Only children changed: the record is stamped all the same, as the sync (GET
        # /v1/sync/changes) follows the updated_at of the record
        instance.updated_at, instance.updated_by = tx.now, tx.actor
        instance.save(update_fields=["updated_at", "updated_by"])
    if wrote and record.snapshot() != existing.snapshot():
        tx.audit(spec.entity, record.id, RevType.UPDATE, record.snapshot(), _rows(record))


def delete(tx: Tx, record: Record) -> None:
    """Removes the record (its children go with it) and records the delete with its snapshot"""
    spec = record.spec
    rows = _rows(record)
    tx.audit(spec.entity, record.id, RevType.DELETE, record.snapshot(), rows)
    for child in spec.children:
        child.model.objects.of(tx.tenant).filter(**{f"{child.parent_attr}_id": record.id}).delete()
    spec.model.objects.of(tx.tenant).filter(id=record.id).delete()
    spec.hooks.after_delete(tx, record)


def present(caller, record: Record) -> dict:
    view = record.view()
    record.spec.hooks.present(caller, record, view)
    return view


def present_all(caller, records: list[Record]) -> list[dict]:
    if records:
        records[0].spec.hooks.preload(caller, records)
    return [present(caller, r) for r in records]


def read_body(spec: Spec, request) -> Record:
    """The body as a record: 400 when it does not parse, 422 when a rule fails"""
    record = read_record(spec, body_of(request))
    errs = Errors()
    check_record(record, errs)
    spec.hooks.check(record, errs)
    errs.check()
    return record


def require_visible(caller, record: Record) -> None:
    """404 when the record belongs to another user and the caller sees only their own"""
    names = record.spec.hooks.owner(caller)
    if names is None:
        return
    if any(record.values.get(n) == caller.user_id for n in names):
        return
    raise problems.not_found()


def answer(caller, spec: Spec, id_: UUID) -> dict:
    record = find(spec, caller.company_id, id_)
    if record is None:
        raise problems.not_found()
    return present(caller, record)


def owner_filter(spec: Spec, caller, queryset):
    """The queryset of the records the caller sees, when they see only their own"""
    owner = spec.hooks.owner(caller)
    if owner is None:
        return queryset
    from django.db.models import Q

    condition = Q(pk__in=[])
    for name in owner:
        condition |= Q(**{spec.field(name).model_attr: caller.user_id})
    return queryset.filter(condition)


def list_records(spec: Spec, caller, tenant: str, origin, page: int, size: int):
    queryset = owner_filter(spec, caller, spec.model.objects.of(tenant))
    columns = columns_of(spec)
    search = [spec.field(name).model_attr for name in spec.search]
    queryset = apply_filters(queryset, columns, origin.params, spec.extra, search)
    queryset = spec.hooks.filter(origin, queryset, tenant)
    ordering = order_by(columns, origin.params)
    total = queryset.count()
    records = [from_instance(spec, i) for i in queryset.order_by(*ordering)[page * size : page * size + size]]
    load_children(spec, tenant, records)
    spec.hooks.load(records)
    return records, total


# ---- the views


class Collection(View):
    spec: Spec = None

    def get(self, request):
        spec = self.spec
        caller = access.authenticate(request)
        caller.require(spec.action("read"))
        origin = origin_of(request)
        page, size = paging(origin)
        tenant = caller.company()
        records, total = list_records(spec, caller, tenant, origin, page, size)
        return page_response(origin, present_all(caller, records), page, size, total)

    def post(self, request):
        spec = self.spec
        caller = access.authenticate(request)
        record = read_body(spec, request)
        check_v7(record.id)
        tenant = caller.allow(spec.action("create"))
        if spec.client_ids and record.id is not None:
            existing = find(spec, tenant, record.id)
            if existing is not None:
                # Sent again: what was created the first time, as it is now
                require_visible(caller, existing)
                return ok(present(caller, existing))
        with Tx(tenant, caller.user_id) as tx:
            spec.hooks.validate(tx, caller, record, None)
            insert(tx, record)
            spec.hooks.after_create(tx, record)
        spec.hooks.after_write()
        view = answer(caller, spec, record.id)
        return created(view, origin_of(request).url.rstrip("/") + "/" + str(record.id))


class Count(View):
    spec: Spec = None

    def get(self, request):
        _, tenant = access.start(request, self.spec.action("read"))
        return ok(self.spec.model.objects.of(tenant).count())


class Item(View):
    spec: Spec = None

    def get(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, self.spec.action("read"), id)
        record = find(self.spec, tenant, id_)
        if record is None:
            raise problems.not_found()
        require_visible(caller, record)
        return ok(present(caller, record))

    def put(self, request, id):
        spec = self.spec
        caller = access.authenticate(request)
        id_ = path_id(id)
        if not is_v7(id_):
            raise problems.bad_request(not_v7_message(id_))
        record = read_body(spec, request)
        record.id = id_
        tenant = caller.company()
        with Tx(tenant, caller.user_id) as tx:
            existing = find(spec, tenant, id_, lock=True)
            is_new = existing is None
            if is_new:
                caller.require(spec.action("create"))
                spec.hooks.validate(tx, caller, record, None)
                insert(tx, record)
                spec.hooks.after_create(tx, record)
            else:
                caller.require(spec.action("update"))
                require_visible(caller, existing)
                # Kept before validate, which may set what the API keeps (a total, a number)
                keep(existing, record)
                spec.hooks.validate(tx, caller, record, existing)
                write(tx, existing, record)
        spec.hooks.after_write()
        if not is_new:
            return no_content()
        return created(answer(caller, spec, id_), origin_of(request).url)

    def delete(self, request, id):
        spec = self.spec
        caller = access.authenticate(request)
        id_ = path_id(id)
        tenant = caller.allow(spec.action("delete"))
        with Tx(tenant, caller.user_id) as tx:
            record = find(spec, tenant, id_, lock=True)
            if record is None:
                raise problems.not_found()
            require_visible(caller, record)
            spec.hooks.before_delete(tx, record)
            delete(tx, record)
        spec.hooks.after_write()
        return no_content()


class Revisions(View):
    spec: Spec = None

    def get(self, request, id):
        spec = self.spec
        caller = access.authenticate(request)
        id_ = path_id(id)
        tenant = caller.allow(spec.action("audit"))
        entries = audit.revisions(tenant, spec.entity, id_)
        # A record made without history (the seed of the signup) has none yet; 404 is for an id
        # that never existed in the company
        if not entries and not exists(spec, tenant, id_):
            raise problems.not_found()
        items = [audit.revision_json(e, present(caller, record_from_snapshot(spec, e.data))) for e in entries]
        return ok(items)


class Trash(View):
    spec: Spec = None

    def get(self, request):
        spec = self.spec
        caller = access.authenticate(request)
        caller.require(spec.trash)
        origin = origin_of(request)
        page, size = paging(origin)
        tenant = caller.company()
        entries, total = audit.trash(tenant, spec.entity, page, size)
        items = [audit.revision_json(e, present(caller, record_from_snapshot(spec, e.data))) for e in entries]
        return page_response(origin, items, page, size, total)


class Restore(View):
    spec: Spec = None

    def post(self, request, id):
        spec = self.spec
        caller = access.authenticate(request)
        id_ = path_id(id)
        tenant = caller.allow(spec.trash)
        with Tx(tenant, caller.user_id) as tx:
            if exists(spec, tenant, id_):
                raise problems.Conflict()
            snapshot = audit.deleted_snapshot(tenant, spec.entity, id_)
            if snapshot is None:
                raise problems.not_found()
            record = record_from_snapshot(spec, snapshot)
            record.id = id_
            spec.hooks.validate(tx, caller, record, None)
            insert(tx, record)
            spec.hooks.after_create(tx, record)
        spec.hooks.after_write()
        return ok(answer(caller, spec, id_))


def routes(prefix: str, spec: Spec) -> list:
    """The URL patterns of a resource at /v1/{prefix}"""

    def view(cls):
        return type(f"{cls.__name__}_{spec.entity}", (cls,), {"spec": spec}).as_view()

    base = f"v1/{prefix}"
    return [
        path(base, view(Collection)),
        path(f"{base}/count", view(Count)),
        path(f"{base}/trash", view(Trash)),
        path(f"{base}/<str:id>", view(Item)),
        path(f"{base}/<str:id>/revisions", view(Revisions)),
        path(f"{base}/<str:id>/restore", view(Restore)),
    ]


def replace_image(caller, spec: Spec, field: str, folder: str, id_: UUID, data: bytes | None) -> None:
    """The image of a record in {tenant}/{folder}/{id}: the new key is written over the record
    (with its history), the old objects go after the commit"""
    from core import images

    tenant = caller.company()
    if not exists(spec, tenant, id_):
        raise problems.not_found()

    def swap(key):
        with Tx(tenant, caller.user_id) as tx:
            existing = find(spec, tenant, id_, lock=True)
            if existing is None:
                raise problems.not_found()
            previous = existing.get(field)
            record = existing.clone()
            record.set(field, key)
            write(tx, existing, record)
        return previous

    images.replace(f"{tenant}/{folder}/{id_}", data, swap)
