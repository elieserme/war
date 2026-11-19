"""
The Django admin of the operators (/django-admin/): each versioned model with the history and
the comparison of reversion-compare, and the recovery of deleted records.
"""

from django.contrib import admin
from reversion_compare.admin import CompareVersionAdmin

from core.models import AuditEntry, DocumentSequence


class TenantAdmin(CompareVersionAdmin):
    """A model of a company: listed with its tenant, filtered by it"""

    list_filter = ("tenant",)
    list_select_related = ("tenant",)
    readonly_fields = ("id", "created_at", "created_by", "updated_at", "updated_by")
    show_full_result_count = False


@admin.register(AuditEntry)
class AuditEntryAdmin(admin.ModelAdmin):
    list_display = ("entity", "object_id", "rev_type", "tenant", "revision")
    list_filter = ("entity", "rev_type")
    search_fields = ("object_id",)
    raw_id_fields = ("revision",)
    show_full_result_count = False

    def has_add_permission(self, request):
        return False

    def has_change_permission(self, request, obj=None):
        return False


@admin.register(DocumentSequence)
class DocumentSequenceAdmin(admin.ModelAdmin):
    list_display = ("tenant", "key", "prefix", "next_value")
    list_filter = ("key",)
