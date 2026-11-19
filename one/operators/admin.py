from django.contrib import admin

from operators import models


@admin.register(models.PlatformAudit)
class PlatformAuditAdmin(admin.ModelAdmin):
    list_display = ("created_at", "account", "action", "target_type", "target_id", "ip")
    list_filter = ("action", "target_type")
    search_fields = ("target_id",)
