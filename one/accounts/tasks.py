"""The jobs of the accounts: the cleanup of expired sessions and invitations, and the retention"""

from datetime import timedelta

from celery import shared_task
from django.conf import settings

from core.audit import now


@shared_task
def cleanup() -> int:
    """Every hour: the sessions expired a week ago and the invitations expired a week ago go (the
    accepted and revoked ones stay, as the record of who joined or was turned away)"""
    from accounts.models import Invitation, RefreshToken
    from operators.models import PlatformSession

    week_ago = now() - timedelta(days=7)
    removed, _ = RefreshToken.objects.filter(expires_at__lt=week_ago).delete()
    platform, _ = PlatformSession.objects.filter(expires_at__lt=week_ago).delete()
    invitations, _ = Invitation.objects.filter(status="pending", expires_at__lt=week_ago).delete()
    return removed + platform + invitations


@shared_task
def retain() -> list[int]:
    """Every hour: the inactive companies warned, then deleted (TENANT_RETENTION_ENABLED)"""
    if not settings.TENANT_RETENTION_ENABLED:
        return [0, 0]
    from accounts.retention import retain as run

    return list(run(now()))
