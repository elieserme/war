"""
The history of the records (docs/02 §7.2) on django-reversion: a write of the company opens a
Tx (one database transaction, one reversion Revision with its user and instant). Each record
it changes gets an AuditEntry in the revision (the entity, the id, create/update/delete and the
record as the API answers it) and a reversion Version of its rows (the record and its children,
before the delete for a delete), which the Django admin compares and recovers.

A record created and changed in the same Tx stays a create; deleted, a delete.
"""

from __future__ import annotations

from datetime import UTC, datetime
from uuid import UUID

from django.contrib.contenttypes.models import ContentType
from django.core import serializers
from django.db import transaction
from reversion.models import Revision, Version

from core.models import AuditEntry, RevType


def now() -> datetime:
    """Now in microseconds, as the database keeps it"""
    return datetime.now(UTC)


class Tx:
    """A write of a company: use as `with Tx(tenant, actor) as tx:`"""

    def __init__(self, tenant: str, actor: UUID | None):
        self.tenant = tenant
        self.actor = actor
        self.now = now()
        self.auditing = True
        self._revision: Revision | None = None
        self._entries: dict[tuple[str, UUID], AuditEntry] = {}
        self._atomic = transaction.atomic()
        self._after: list = []

    def __enter__(self) -> Tx:
        self._atomic.__enter__()
        return self

    def __exit__(self, kind, error, trace):
        return self._atomic.__exit__(kind, error, trace)

    def on_commit(self, fn):
        transaction.on_commit(fn)

    def revision(self) -> Revision:
        if self._revision is None:
            self._revision = Revision.objects.create(
                date_created=self.now, user_id=self.actor if self.actor else None, comment=""
            )
        return self._revision

    def audit(self, entity: str, id_: UUID, rev: RevType, data: dict, rows=()) -> None:
        """Records the change of a record: its snapshot and the versions of its rows"""
        if not self.auditing:
            return
        revision = self.revision()
        key = (entity, id_)
        entry = self._entries.get(key)
        if entry is None:
            entry = AuditEntry(
                revision=revision, tenant_id=self.tenant, entity=entity, object_id=id_, rev_type=rev, data=data
            )
            self._entries[key] = entry
        else:
            entry.rev_type = RevType.CREATE if entry.rev_type == RevType.CREATE and rev != RevType.DELETE else rev
            entry.data = data
        entry.save()
        for row in rows:
            self.version(row)

    def version(self, instance) -> None:
        """The reversion Version of a row in the revision (replaced when written again)"""
        revision = self.revision()
        content_type = ContentType.objects.get_for_model(type(instance))
        serialized = serializers.serialize("json", [instance])
        Version.objects.update_or_create(
            revision=revision,
            content_type=content_type,
            object_id=str(instance.pk),
            db="default",
            defaults={"format": "json", "serialized_data": serialized, "object_repr": str(instance)[:191]},
        )


def revision_json(entry: AuditEntry, data) -> dict:
    revision = entry.revision
    return {
        "revision": revision.id,
        "timestamp": revision.date_created,
        "userId": str(revision.user_id) if revision.user_id else None,
        "type": RevType(entry.rev_type).label,
        "data": data,
    }


def revisions(tenant: str, entity: str, id_: UUID) -> list[AuditEntry]:
    """The history of a record, oldest first"""
    return list(
        AuditEntry.objects.filter(tenant_id=tenant, entity=entity, object_id=id_)
        .select_related("revision")
        .order_by("revision_id")
    )


def _deleted(tenant: str, entity: str):
    """Entries whose record's last revision is a delete: deleted and not restored since"""
    from django.db.models import Max, OuterRef, Subquery

    last = (
        AuditEntry.objects.filter(tenant_id=tenant, entity=entity, object_id=OuterRef("object_id"))
        .values("object_id")
        .annotate(last=Max("revision_id"))
        .values("last")
    )
    return AuditEntry.objects.filter(
        tenant_id=tenant, entity=entity, rev_type=RevType.DELETE, revision_id=Subquery(last[:1])
    )


def trash(tenant: str, entity: str, page: int, size: int) -> tuple[list[AuditEntry], int]:
    query = _deleted(tenant, entity)
    items = list(query.select_related("revision").order_by("-revision_id")[page * size : page * size + size])
    return items, query.count()


def deleted_snapshot(tenant: str, entity: str, id_: UUID) -> dict | None:
    entry = _deleted(tenant, entity).filter(object_id=id_).first()
    return entry.data if entry else None
