"""
The platform (docs/10 §3.1): the operators are Django users (is_staff) in the platform's groups,
with TOTP by allauth.mfa; their sessions (refresh tokens that rotate) and the audit of what each
one did.
"""

from django.conf import settings
from django.db import models
from django.db.models import Q

from core.ids import new_id


class PlatformSession(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.CASCADE, related_name="+")
    family_id = models.UUIDField(db_index=True)
    token_hash = models.CharField(max_length=64, unique=True)
    expires_at = models.DateTimeField()
    revoked_at = models.DateTimeField(null=True, blank=True)
    user_agent = models.CharField(max_length=500, null=True, blank=True)
    ip = models.CharField(max_length=45, null=True, blank=True)
    created_at = models.DateTimeField()

    class Meta:
        indexes = [
            models.Index(fields=["account"], condition=Q(revoked_at__isnull=True), name="ix_platform_session_live")
        ]

    def __str__(self):
        return f"{self.account_id} {self.family_id}"


class PlatformAudit(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.PROTECT, null=True, blank=True, related_name="+")
    action = models.CharField(max_length=100)
    target_type = models.CharField(max_length=50, null=True, blank=True)
    target_id = models.CharField(max_length=100, null=True, blank=True)
    data = models.JSONField(default=dict)
    ip = models.CharField(max_length=45, null=True, blank=True)
    created_at = models.DateTimeField(db_index=True)

    class Meta:
        indexes = [models.Index(fields=["target_type", "target_id"], name="ix_platform_audit_target")]

    def __str__(self):
        return f"{self.action} {self.target_type} {self.target_id}"
