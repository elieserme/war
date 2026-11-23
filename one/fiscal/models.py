"""
The fiscal settings of a company (docs/11 §3) and the token of the ACBr API (§2), as the Go API's
fiscal_settings and acbr_token. The certificate A1 and its password stay at the ACBr API: only what
it answers of the certificate is kept. The credentials of the prefecture are sealed (core.sealer),
to send them again with every change of the NFS-e configuration.
"""

from django.contrib.postgres.fields import ArrayField
from django.db import models
from django.db.models import Q

from core.models import TenantModel

ENVIRONMENTS = ("homologacao", "producao")


class FiscalSettings(models.Model):
    tenant = models.OneToOneField("accounts.Company", models.CASCADE, primary_key=True, related_name="+")
    nfe_enabled = models.BooleanField(default=False)
    nfe_environment = models.CharField(max_length=20, default="homologacao")
    nfe_series = models.SmallIntegerField(default=1)
    nfe_next_number_homologacao = models.IntegerField(default=1)
    nfe_next_number_producao = models.IntegerField(default=1)
    nfe_operation_nature = models.CharField(max_length=60, default="Venda de mercadoria")
    nfe_cfop_internal = models.CharField(max_length=4, default="5102")
    nfe_cfop_interstate = models.CharField(max_length=4, default="6102")
    nfe_additional_info = models.CharField(max_length=2000, null=True, blank=True)
    nfse_enabled = models.BooleanField(default=False)
    nfse_environment = models.CharField(max_length=20, default="homologacao")
    nfse_provider = models.CharField(max_length=100, null=True, blank=True)
    nfse_city_environments = ArrayField(models.CharField(max_length=20), default=list, blank=True)
    nfse_city_credentials = ArrayField(models.CharField(max_length=30), default=list, blank=True)
    nfse_national_code = models.CharField(max_length=6, null=True, blank=True)
    nfse_municipal_code = models.CharField(max_length=20, null=True, blank=True)
    nfse_iss_rate = models.DecimalField(max_digits=5, decimal_places=2, null=True, blank=True)
    nfse_special_regime = models.SmallIntegerField(default=0)
    nfse_prefecture_sealed = models.TextField(null=True, blank=True)
    certificate_subject = models.CharField(max_length=500, null=True, blank=True)
    certificate_cnpj = models.CharField(max_length=14, null=True, blank=True)
    certificate_issuer = models.CharField(max_length=500, null=True, blank=True)
    certificate_serial = models.CharField(max_length=100, null=True, blank=True)
    certificate_thumbprint = models.CharField(max_length=100, null=True, blank=True)
    certificate_valid_from = models.DateTimeField(null=True, blank=True)
    certificate_valid_until = models.DateTimeField(null=True, blank=True)
    certificate_uploaded_at = models.DateTimeField(null=True, blank=True)
    certificate_uploaded_by = models.UUIDField(null=True, blank=True)
    # The nearest warning of the expiry sent (30, 7, 1, 0 days); null after a new certificate
    certificate_warned_days = models.SmallIntegerField(null=True, blank=True)
    # When the company was sent to the ACBr API; null after a change of its registration
    acbr_synced_at = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField(null=True, blank=True)
    created_by = models.UUIDField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(
                condition=Q(nfe_environment__in=ENVIRONMENTS), name="ck_fiscal_settings_nfe_environment"
            ),
            models.CheckConstraint(
                condition=Q(nfse_environment__in=ENVIRONMENTS), name="ck_fiscal_settings_nfse_environment"
            ),
        ]

    def __str__(self):
        return f"fiscal settings of {self.tenant_id}"


class AcbrToken(models.Model):
    """The one token of the ACBr API, shared by the workers: its endpoint takes 4 requests an hour"""

    id = models.SmallIntegerField(primary_key=True, default=1)
    access_token = models.TextField()
    expires_at = models.DateTimeField()
    updated_at = models.DateTimeField()

    class Meta:
        constraints = [models.CheckConstraint(condition=Q(id=1), name="ck_acbr_token_single")]

    def __str__(self):
        return f"ACBr token until {self.expires_at}"


KINDS = ("nfe", "nfse")
SOURCES = ("service_order", "sales_order")
# denied: an NF-e the SEFAZ denied (denegada); its number is used
STATUSES = ("pending", "authorized", "rejected", "error", "cancelling", "cancelled", "denied")


class FiscalDocument(TenantModel):
    """
    A fiscal document of the company (docs/11 §4): an NFS-e (later an NF-e) of a service order or a
    sale, sent to the ACBr API with its id as the referencia (a resend does not duplicate) and
    followed by the job until its final status. request is the body sent, kept to send it again.
    """

    kind = models.CharField(max_length=5)
    environment = models.CharField(max_length=20)
    source_type = models.CharField(max_length=20)
    source_id = models.UUIDField()
    source_code = models.CharField(max_length=30)
    status = models.CharField(max_length=12, default="pending")
    acbr_id = models.CharField(max_length=100, null=True, blank=True)
    series = models.CharField(max_length=5, null=True, blank=True)
    number = models.CharField(max_length=20, null=True, blank=True)
    access_key = models.CharField(max_length=60, null=True, blank=True)
    verification_code = models.CharField(max_length=60, null=True, blank=True)
    link_url = models.CharField(max_length=1000, null=True, blank=True)
    customer_name = models.CharField(max_length=300, null=True, blank=True)
    amount = models.DecimalField(max_digits=15, decimal_places=2)
    request = models.JSONField()
    messages = models.JSONField(default=list)
    issued_at = models.DateTimeField(null=True, blank=True)
    authorized_at = models.DateTimeField(null=True, blank=True)
    xml_path = models.CharField(max_length=255, null=True, blank=True)
    pdf_path = models.CharField(max_length=255, null=True, blank=True)
    cancel_reason = models.CharField(max_length=255, null=True, blank=True)
    cancel_requested_at = models.DateTimeField(null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    # When the job asks the ACBr API again (pending and cancelling)
    next_check_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(kind__in=KINDS), name="ck_fiscal_document_kind"),
            models.CheckConstraint(condition=Q(environment__in=ENVIRONMENTS), name="ck_fiscal_document_environment"),
            models.CheckConstraint(condition=Q(source_type__in=SOURCES), name="ck_fiscal_document_source_type"),
            models.CheckConstraint(condition=Q(status__in=STATUSES), name="ck_fiscal_document_status"),
            # One live document of a kind per source: after a rejection or an error it is issued again
            models.UniqueConstraint(
                fields=["tenant", "source_type", "source_id", "kind"],
                condition=Q(status__in=("pending", "authorized", "cancelling")),
                name="uq_fiscal_document_source",
            ),
            # A number of an NF-e is used once; a rejected one (or one the ACBr API refused) is issued again
            models.UniqueConstraint(
                fields=["tenant", "environment", "series", "number"],
                condition=Q(kind="nfe") & ~Q(status__in=("rejected", "error")),
                name="uq_fiscal_document_number",
            ),
        ]
        indexes = [
            models.Index(fields=["tenant", "created_at"], name="ix_fiscal_document_created_at"),
            models.Index(
                fields=["next_check_at"],
                condition=Q(status__in=("pending", "cancelling")),
                name="ix_fiscal_document_next_check",
            ),
        ]

    def __str__(self):
        return f"{self.kind} {self.number or self.id} ({self.status})"


EVENT_KINDS = ("correction", "inutilization")
EVENT_STATUSES = ("pending", "registered", "rejected", "error")


class FiscalEvent(TenantModel):
    """
    An event of an NF-e (docs/11 §11.4): the carta de correção of an authorized NF-e (document,
    sequence) or the inutilização of numbers never used (series, number_start, number_end, year),
    sent to the ACBr API and followed by the job until the SEFAZ registers or rejects it.
    """

    kind = models.CharField(max_length=15)
    environment = models.CharField(max_length=20)
    document = models.ForeignKey(
        FiscalDocument, models.CASCADE, null=True, blank=True, related_name="events", db_index=False
    )
    sequence = models.SmallIntegerField(null=True, blank=True)
    series = models.SmallIntegerField(null=True, blank=True)
    number_start = models.IntegerField(null=True, blank=True)
    number_end = models.IntegerField(null=True, blank=True)
    year = models.SmallIntegerField(null=True, blank=True)
    # The correction or the justificativa
    text = models.CharField(max_length=1000)
    status = models.CharField(max_length=12, default="pending")
    acbr_id = models.CharField(max_length=100, null=True, blank=True)
    protocol = models.CharField(max_length=60, null=True, blank=True)
    messages = models.JSONField(default=list)
    xml_path = models.CharField(max_length=255, null=True, blank=True)
    pdf_path = models.CharField(max_length=255, null=True, blank=True)
    next_check_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(kind__in=EVENT_KINDS), name="ck_fiscal_event_kind"),
            models.CheckConstraint(condition=Q(environment__in=ENVIRONMENTS), name="ck_fiscal_event_environment"),
            models.CheckConstraint(condition=Q(status__in=EVENT_STATUSES), name="ck_fiscal_event_status"),
            models.CheckConstraint(
                condition=~Q(kind="correction") | Q(document__isnull=False, sequence__gte=1, sequence__lte=20),
                name="ck_fiscal_event_correction",
            ),
            models.CheckConstraint(
                condition=~Q(kind="inutilization")
                | Q(
                    series__isnull=False,
                    year__isnull=False,
                    number_start__gte=1,
                    number_end__gte=models.F("number_start"),
                ),
                name="ck_fiscal_event_inutilization",
            ),
        ]
        indexes = [
            models.Index(fields=["tenant", "document", "created_at"], name="ix_fiscal_event_document_id"),
            models.Index(fields=["tenant", "kind", "created_at"], name="ix_fiscal_event_kind"),
            models.Index(fields=["next_check_at"], condition=Q(status="pending"), name="ix_fiscal_event_next_check"),
        ]

    def __str__(self):
        return f"{self.kind} {self.id} ({self.status})"


TAX_REGIMES = ("mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real")


class PlatformFiscalSettings(models.Model):
    """
    The issuer of the NFS-e of the subscriptions (docs/11 §8), one row (id 1): decisao.net, one more
    empresa of the same ACBr account, its NFS-e settings and what the ACBr API answered about its
    certificate (the .pfx and its password stay at the ACBr)
    """

    id = models.SmallIntegerField(primary_key=True, default=1)
    cnpj = models.CharField(max_length=14, null=True, blank=True)
    legal_name = models.CharField(max_length=255, null=True, blank=True)
    trade_name = models.CharField(max_length=255, null=True, blank=True)
    municipal_registration = models.CharField(max_length=50, null=True, blank=True)
    tax_regime = models.CharField(max_length=30, default="simples_nacional")
    email = models.CharField(max_length=255, null=True, blank=True)
    phone = models.CharField(max_length=30, null=True, blank=True)
    zip_code = models.CharField(max_length=8, null=True, blank=True)
    street = models.CharField(max_length=255, null=True, blank=True)
    number = models.CharField(max_length=255, null=True, blank=True)
    complement = models.CharField(max_length=255, null=True, blank=True)
    district = models.CharField(max_length=255, null=True, blank=True)
    city = models.CharField(max_length=255, null=True, blank=True)
    city_ibge_code = models.CharField(max_length=7, null=True, blank=True)
    state = models.CharField(max_length=2, null=True, blank=True)
    nfse_enabled = models.BooleanField(default=False)
    nfse_environment = models.CharField(max_length=20, default="homologacao")
    nfse_provider = models.CharField(max_length=100, null=True, blank=True)
    nfse_city_environments = ArrayField(models.CharField(max_length=20), default=list, blank=True)
    nfse_city_credentials = ArrayField(models.CharField(max_length=30), default=list, blank=True)
    nfse_national_code = models.CharField(max_length=6, null=True, blank=True)
    nfse_municipal_code = models.CharField(max_length=20, null=True, blank=True)
    nfse_iss_rate = models.DecimalField(max_digits=5, decimal_places=2, null=True, blank=True)
    nfse_special_regime = models.SmallIntegerField(default=0)
    nfse_description = models.CharField(max_length=500, null=True, blank=True)
    certificate_subject = models.CharField(max_length=500, null=True, blank=True)
    certificate_cnpj = models.CharField(max_length=14, null=True, blank=True)
    certificate_issuer = models.CharField(max_length=500, null=True, blank=True)
    certificate_serial = models.CharField(max_length=100, null=True, blank=True)
    certificate_thumbprint = models.CharField(max_length=100, null=True, blank=True)
    certificate_valid_from = models.DateTimeField(null=True, blank=True)
    certificate_valid_until = models.DateTimeField(null=True, blank=True)
    certificate_uploaded_at = models.DateTimeField(null=True, blank=True)
    certificate_uploaded_by = models.UUIDField(null=True, blank=True)
    acbr_synced_at = models.DateTimeField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)

    class Meta:
        db_table = "platform_fiscal_settings"
        constraints = [
            models.CheckConstraint(condition=Q(id=1), name="ck_platform_fiscal_settings_one"),
            models.CheckConstraint(
                condition=Q(tax_regime__in=TAX_REGIMES), name="ck_platform_fiscal_settings_tax_regime"
            ),
            models.CheckConstraint(
                condition=Q(nfse_environment__in=ENVIRONMENTS), name="ck_platform_fiscal_settings_nfse_environment"
            ),
        ]

    def __str__(self):
        return f"platform fiscal settings {self.cnpj or ''}"


PLATFORM_STATUSES = ("pending", "authorized", "rejected", "error", "cancelling", "cancelled")


class PlatformFiscalDocument(models.Model):
    """
    The NFS-e of a paid invoice (docs/11 §8), issued by decisao.net to the company: the fields of
    FiscalDocument, the invoice as the source. Kept when the company is deleted (the invoice too).
    The properties tenant_id, source_type, source_id and source_code let the code of the documents
    of the companies follow it.
    """

    platform = True

    id = models.UUIDField(primary_key=True, editable=False)
    company_id = models.CharField(max_length=14)
    invoice = models.ForeignKey("billing.Invoice", models.PROTECT, related_name="+", db_index=False)
    invoice_number = models.BigIntegerField()
    kind = models.CharField(max_length=5, default="nfse")
    environment = models.CharField(max_length=20)
    status = models.CharField(max_length=12, default="pending")
    acbr_id = models.CharField(max_length=100, null=True, blank=True)
    series = models.CharField(max_length=5, null=True, blank=True)
    number = models.CharField(max_length=20, null=True, blank=True)
    access_key = models.CharField(max_length=60, null=True, blank=True)
    verification_code = models.CharField(max_length=60, null=True, blank=True)
    link_url = models.CharField(max_length=1000, null=True, blank=True)
    customer_name = models.CharField(max_length=300, null=True, blank=True)
    amount = models.DecimalField(max_digits=15, decimal_places=2)
    request = models.JSONField()
    messages = models.JSONField(default=list)
    issued_at = models.DateTimeField(null=True, blank=True)
    authorized_at = models.DateTimeField(null=True, blank=True)
    xml_path = models.CharField(max_length=255, null=True, blank=True)
    pdf_path = models.CharField(max_length=255, null=True, blank=True)
    cancel_reason = models.CharField(max_length=255, null=True, blank=True)
    cancel_requested_at = models.DateTimeField(null=True, blank=True)
    cancelled_at = models.DateTimeField(null=True, blank=True)
    next_check_at = models.DateTimeField(null=True, blank=True)
    created_at = models.DateTimeField()
    created_by = models.UUIDField(null=True, blank=True)
    updated_at = models.DateTimeField(null=True, blank=True)
    updated_by = models.UUIDField(null=True, blank=True)

    class Meta:
        db_table = "platform_fiscal_document"
        constraints = [
            models.CheckConstraint(condition=Q(kind="nfse"), name="ck_platform_fiscal_document_kind"),
            models.CheckConstraint(
                condition=Q(environment__in=ENVIRONMENTS), name="ck_platform_fiscal_document_environment"
            ),
            models.CheckConstraint(
                condition=Q(status__in=PLATFORM_STATUSES), name="ck_platform_fiscal_document_status"
            ),
            # One live NFS-e per invoice: after a rejection, an error or a cancellation it is issued again
            models.UniqueConstraint(
                fields=["invoice"],
                condition=Q(status__in=("pending", "authorized", "cancelling")),
                name="uq_platform_fiscal_document_invoice",
            ),
        ]
        indexes = [
            models.Index(fields=["invoice", "created_at"], name="ix_platform_fiscal_doc_invoice"),
            models.Index(fields=["company_id", "created_at"], name="ix_platform_fiscal_doc_company"),
            models.Index(fields=["created_at"], name="ix_platform_fiscal_doc_created"),
            models.Index(
                fields=["next_check_at"],
                condition=Q(status__in=("pending", "cancelling")),
                name="ix_platform_fiscal_doc_next",
            ),
        ]

    def __str__(self):
        return f"nfse {self.number or self.id} of invoice {self.invoice_number} ({self.status})"

    @property
    def tenant_id(self) -> str:
        return self.company_id

    @property
    def source_type(self) -> str:
        return "invoice"

    @property
    def source_id(self):
        return self.invoice_id

    @property
    def source_code(self) -> str:
        return str(self.invoice_number)
