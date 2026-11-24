"""
The base of the models (docs/02 §6, §7): the standard columns, the company of every company
table, and the audit index that goes with django-reversion's versions.
"""

from django.db import models

from core.ids import new_id


class Stamped(models.Model):
    """The standard columns (@std): a UUID v7 id and who created and changed the row when"""

    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    created_at = models.DateTimeField(null=True, blank=True)
    created_by = models.UUIDField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)

    class Meta:
        abstract = True


class TenantQuerySet(models.QuerySet):
    def of(self, tenant: str):
        """The rows of the company: every query of a company table goes through it"""
        if not tenant:
            raise RuntimeError("a query of the company tables without a company")
        return self.filter(tenant_id=tenant)


class TenantModel(Stamped):
    """A row of a company (docs/02 §6.1): the company is the CNPJ, never taken from a request"""

    tenant = models.ForeignKey("accounts.Company", on_delete=models.CASCADE, related_name="+", db_index=False)

    objects = TenantQuerySet.as_manager()

    class Meta:
        abstract = True


class RevType(models.IntegerChoices):
    CREATE = 0, "create"
    UPDATE = 1, "update"
    DELETE = 2, "delete"


class AuditEntry(models.Model):
    """
    One record changed in one revision (docs/02 §7.2): the company, the entity, the id and the
    kind of the change. The record itself is django-reversion's Version of the same revision
    (with its children followed); this index is what the history and the trash are read by.
    """

    revision = models.ForeignKey("reversion.Revision", on_delete=models.CASCADE, related_name="entries")
    tenant = models.ForeignKey("accounts.Company", on_delete=models.CASCADE, related_name="+", db_index=False)
    entity = models.CharField(max_length=60)
    object_id = models.UUIDField()
    rev_type = models.SmallIntegerField(choices=RevType.choices)
    # The record as the API answered it at this revision (the data of the history and the trash)
    data = models.JSONField()

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["revision", "entity", "object_id"], name="uq_audit_entry_revision_object")
        ]
        indexes = [
            models.Index(fields=["tenant", "entity", "object_id"], name="ix_audit_entry_object"),
            models.Index(fields=["tenant", "entity", "rev_type"], name="ix_audit_entry_trash"),
            # The deletes the sync reads (GET /v1/sync/changes), in the order of the revisions
            models.Index(
                fields=["tenant", "revision"], name="ix_audit_entry_sync_delete", condition=models.Q(rev_type=2)
            ),
        ]

    def __str__(self):
        return f"{self.entity} {self.object_id} r{self.revision_id}"


class DocumentSequence(models.Model):
    """The numbering of the documents of a company (docs/02 §10)"""

    tenant = models.ForeignKey("accounts.Company", on_delete=models.CASCADE, related_name="+")
    key = models.CharField(max_length=50)
    prefix = models.CharField(max_length=20, default="")
    padding = models.SmallIntegerField(default=6)
    next_value = models.BigIntegerField(default=1)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "key"], name="uq_document_sequence_key")]

    def __str__(self):
        return f"{self.tenant_id} {self.key}"


def versioned(model, **options) -> None:
    """Registers the model with django-reversion, replacing the registration the admin made
    (CompareVersionAdmin registers its model without the follow of the app)"""
    import reversion

    if reversion.is_registered(model):
        reversion.unregister(model)
    reversion.register(model, **options)


class Attachment(TenantModel):
    """
    A file of a record (docs/02 §9.4): entity_type is its resource ('service_orders' for now) and
    entity_id its id, with no foreign key; a photo keeps its thumbnail too (thumb_path)
    """

    KINDS = ("document", "photo", "other")

    entity_type = models.CharField(max_length=40)
    entity_id = models.UUIDField()
    kind = models.CharField(max_length=20, default="document")
    path = models.CharField(max_length=500)
    thumb_path = models.CharField(max_length=500, null=True, blank=True)
    file_name = models.CharField(max_length=255)
    mime_type = models.CharField(max_length=100)
    size_bytes = models.IntegerField()
    checksum_sha256 = models.CharField(max_length=64)
    description = models.CharField(max_length=255, null=True, blank=True)

    class Meta:
        indexes = [models.Index(fields=["tenant", "entity_type", "entity_id"], name="ix_attachment_entity")]
        constraints = [
            models.CheckConstraint(
                condition=models.Q(kind__in=("document", "photo", "other")), name="ck_attachment_kind"
            )
        ]

    def __str__(self):
        return self.file_name


class SyncDevice(models.Model):
    """
    A device of an offline client (docs/13 §3.1): the id is made by the app (the primary key alone,
    as the other client ids, docs/12 §3.4), the number is short and sequential in the company (it
    goes in the provisional codes), pending is how many items wait in its queue, as it last told.
    Not audited: it is not a record of the company's business.
    """

    PLATFORMS = ("ios", "android", "windows")

    id = models.UUIDField(primary_key=True, editable=False)
    tenant = models.ForeignKey("accounts.Company", on_delete=models.CASCADE, related_name="+", db_index=False)
    user = models.ForeignKey("accounts.User", models.PROTECT, related_name="+")
    number = models.IntegerField()
    platform = models.CharField(max_length=10)
    name = models.CharField(max_length=100, null=True, blank=True)
    app_version = models.CharField(max_length=30, null=True, blank=True)
    push_token = models.CharField(max_length=255, null=True, blank=True)
    pending = models.IntegerField(default=0)
    last_seen_at = models.DateTimeField()
    revoked_at = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField()
    # The last silent push (docs/13 §3.4, core/push.py): at most one every 5 minutes
    pushed_at = models.DateTimeField(null=True, blank=True)

    objects = TenantQuerySet.as_manager()

    class Meta:
        indexes = [models.Index(fields=["tenant", "user"], name="ix_sync_device_user_id")]
        constraints = [
            models.UniqueConstraint(fields=["tenant", "number"], name="uq_sync_device_number"),
            models.CheckConstraint(condition=models.Q(pending__gte=0), name="ck_sync_device_pending"),
            models.CheckConstraint(
                condition=models.Q(platform__in=("ios", "android", "windows")), name="ck_sync_device_platform"
            ),
        ]

    def __str__(self):
        return f"{self.tenant_id} #{self.number}"
