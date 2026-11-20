"""The support tickets in the Django admin, read by the operators (the answers go through /v1/platform)"""

from django.contrib import admin

from support import models


class MessageInline(admin.StackedInline):
    model = models.SupportMessage
    extra = 0
    fields = ("author", "author_name", "body", "created_at")
    readonly_fields = fields
    can_delete = False


@admin.register(models.SupportTicket)
class SupportTicketAdmin(admin.ModelAdmin):
    list_display = ("number", "subject", "company", "user", "category", "status", "last_message_at")
    list_filter = ("status", "category")
    search_fields = ("number", "subject", "company__id", "company__trade_name")
    raw_id_fields = ("company", "user", "account", "closed_by")
    inlines = [MessageInline]


@admin.register(models.SupportAttachment)
class SupportAttachmentAdmin(admin.ModelAdmin):
    list_display = ("file_name", "content_type", "size_bytes", "created_at")
    raw_id_fields = ("message",)
