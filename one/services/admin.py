from django.contrib import admin

from core.admin import TenantAdmin
from services.models import (
    ServiceOrder,
    ServiceOrderAnswer,
    ServiceOrderEquipment,
    ServiceOrderItem,
    ServiceOrderQuestion,
    ServiceOrderStatusHistory,
)


class EquipmentInline(admin.StackedInline):
    model = ServiceOrderEquipment
    extra = 0
    exclude = ("tenant", "created_by", "updated_by")


class ItemInline(admin.TabularInline):
    model = ServiceOrderItem
    extra = 0
    raw_id_fields = ("product", "technician")
    exclude = ("tenant", "created_by", "updated_by")


class AnswerInline(admin.TabularInline):
    model = ServiceOrderAnswer
    extra = 0
    raw_id_fields = ("question",)
    exclude = ("tenant", "created_by", "updated_by")


class HistoryInline(admin.TabularInline):
    model = ServiceOrderStatusHistory
    extra = 0
    can_delete = False
    readonly_fields = ("from_status", "to_status", "notes", "changed_at", "created_by")
    exclude = ("tenant", "updated_by")

    def has_add_permission(self, request, obj=None):
        return False


@admin.register(ServiceOrder)
class ServiceOrderAdmin(TenantAdmin):
    list_display = ("code", "status", "priority", "customer", "total", "opened_at", "tenant")
    list_filter = ("tenant", "status", "priority")
    search_fields = ("code", "contact_name", "reported_issue")
    raw_id_fields = ("customer", "store", "warehouse", "technician", "attendant", "sales_order", "payment_term")
    inlines = [EquipmentInline, ItemInline, AnswerInline, HistoryInline]


@admin.register(ServiceOrderQuestion)
class ServiceOrderQuestionAdmin(TenantAdmin):
    list_display = ("question", "answer_type", "required", "position", "active", "tenant")
    list_filter = ("tenant", "answer_type", "active")
    search_fields = ("question",)
