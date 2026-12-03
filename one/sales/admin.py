from django.contrib import admin

from core.admin import TenantAdmin
from sales.models import ContractTemplate, SalesOrder, SalesOrderItem, SalesOrderPayment


class ItemInline(admin.TabularInline):
    model = SalesOrderItem
    extra = 0
    raw_id_fields = ("product",)
    exclude = ("tenant", "created_by", "updated_by")


class PaymentInline(admin.TabularInline):
    model = SalesOrderPayment
    extra = 0
    raw_id_fields = ("payment_method",)
    exclude = ("tenant", "created_by", "updated_by")


@admin.register(SalesOrder)
class SalesOrderAdmin(TenantAdmin):
    list_display = ("code", "status", "channel", "customer_name", "total", "issue_date", "tenant")
    list_filter = ("tenant", "status", "channel")
    search_fields = ("code", "customer_name", "customer_document")
    raw_id_fields = ("customer", "store", "warehouse", "seller", "cash_session", "payment_term")
    inlines = [ItemInline, PaymentInline]


@admin.register(ContractTemplate)
class ContractTemplateAdmin(TenantAdmin):
    list_display = ("name", "kind", "tenant")
    list_filter = ("tenant", "kind")
    search_fields = ("name",)
