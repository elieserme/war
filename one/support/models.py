"""
The support tickets (docs/04 §15): global tables, like the invoices (no tenant): every query of
the company filters by company. A ticket belongs to its company and to a user of it; its messages
are the company's side (user) or the support's (operator, a platform account), each with up to 5
files in S3 under {company}/support/{ticket}/.
"""

from django.conf import settings
from django.db import models
from django.db.models import Q

from core.ids import new_id

STATUSES = ("waiting_support", "waiting_user", "closed")
CATEGORIES = ("question", "problem", "billing", "suggestion")
SIDES = ("user", "operator")


class SupportTicket(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    # Global, from the counter "support_ticket" (billing.Counter)
    number = models.BigIntegerField(unique=True)
    company = models.ForeignKey("accounts.Company", models.CASCADE, related_name="+")
    # Null once the user is deleted: the ticket stays with the company
    user = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    subject = models.CharField(max_length=200)
    category = models.CharField(max_length=20)
    status = models.CharField(max_length=20)
    opened_by = models.CharField(max_length=10)
    # The operator who opened it, when opened_by is operator
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    last_message_at = models.DateTimeField()
    closed_at = models.DateTimeField(null=True, blank=True)
    closed_by = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    created_at = models.DateTimeField()
    updated_at = models.DateTimeField(null=True, blank=True)

    class Meta:
        constraints = [
            models.CheckConstraint(condition=Q(status__in=STATUSES), name="ck_support_ticket_status"),
            models.CheckConstraint(condition=Q(category__in=CATEGORIES), name="ck_support_ticket_category"),
            models.CheckConstraint(condition=Q(opened_by__in=SIDES), name="ck_support_ticket_opened_by"),
        ]
        indexes = [
            models.Index(fields=["company", "-last_message_at"], name="ix_support_ticket_company"),
            models.Index(fields=["status", "-last_message_at"], name="ix_support_ticket_status"),
        ]

    def __str__(self):
        return f"#{self.number} {self.subject}"


class SupportMessage(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    ticket = models.ForeignKey(SupportTicket, models.CASCADE, related_name="messages")
    author = models.CharField(max_length=10)
    user = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    account = models.ForeignKey(settings.AUTH_USER_MODEL, models.SET_NULL, null=True, blank=True, related_name="+")
    # The name then: it stays when the user or the account is deleted
    author_name = models.CharField(max_length=255)
    body = models.TextField()
    created_at = models.DateTimeField()

    class Meta:
        constraints = [models.CheckConstraint(condition=Q(author__in=SIDES), name="ck_support_message_author")]
        indexes = [models.Index(fields=["ticket", "created_at"], name="ix_support_message_ticket")]

    def __str__(self):
        return f"{self.ticket_id} {self.author}"


class SupportAttachment(models.Model):
    id = models.UUIDField(primary_key=True, default=new_id, editable=False)
    message = models.ForeignKey(SupportMessage, models.CASCADE, related_name="attachments")
    file_name = models.CharField(max_length=255)
    content_type = models.CharField(max_length=100)
    size_bytes = models.BigIntegerField()
    storage_key = models.CharField(max_length=500)
    created_at = models.DateTimeField()

    def __str__(self):
        return self.file_name
