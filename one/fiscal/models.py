"""
The fiscal settings of a company (docs/11 §3) and the token of the ACBr API (§2), as the Go API's
fiscal_settings and acbr_token. The certificate A1 and its password stay at the ACBr API: only what
it answers of the certificate is kept. The credentials of the prefecture are sealed (core.sealer),
to send them again with every change of the NFS-e configuration.
"""

from django.contrib.postgres.fields import ArrayField
from django.db import models
from django.db.models import Q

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
