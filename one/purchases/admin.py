from django.contrib import admin

from core.admin import TenantAdmin
from purchases.models import PurchaseOrder, PurchaseOrderItem, PurchaseReceipt, PurchaseReceiptItem


class OrderItemInline(admin.TabularInline):
    model = PurchaseOrderItem
    extra = 0
    raw_id_fields = ("product",)
    exclude = ("tenant", "created_by", "updated_by")


class ReceiptItemInline(admin.TabularInline):
    model = PurchaseReceiptItem
    extra = 0
    raw_id_fields = ("product", "purchase_order_item")
    exclude = ("tenant", "created_by", "updated_by")


@admin.register(PurchaseOrder)
class PurchaseOrderAdmin(TenantAdmin):
    list_display = ("code", "status", "supplier", "total", "issue_date", "tenant")
    list_filter = ("tenant", "status")
    search_fields = ("code", "notes")
    raw_id_fields = ("supplier", "store", "warehouse", "payment_term")
    inlines = [OrderItemInline]


@admin.register(PurchaseReceipt)
class PurchaseReceiptAdmin(TenantAdmin):
    list_display = ("code", "status", "supplier", "invoice_number", "total", "tenant")
    list_filter = ("tenant", "status")
    search_fields = ("code", "invoice_number", "invoice_key")
    raw_id_fields = ("purchase_order", "supplier", "warehouse", "payment_term", "financial_category")
    inlines = [ReceiptItemInline]
