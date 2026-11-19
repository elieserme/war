from django.contrib import admin

from core.admin import TenantAdmin
from stock.models import (
    InventoryCount,
    InventoryCountItem,
    StockBalance,
    StockMovement,
    StockTransfer,
    StockTransferItem,
)


class ReadOnly(admin.ModelAdmin):
    """Kept by the stock service: never changed by hand"""

    def has_add_permission(self, request):
        return False

    def has_change_permission(self, request, obj=None):
        return False

    def has_delete_permission(self, request, obj=None):
        return False


@admin.register(StockBalance)
class StockBalanceAdmin(ReadOnly):
    list_display = ("product", "warehouse", "quantity", "reserved_quantity", "average_cost", "tenant")
    list_filter = ("tenant",)


@admin.register(StockMovement)
class StockMovementAdmin(ReadOnly):
    list_display = ("occurred_at", "product", "warehouse", "direction", "reason", "quantity", "balance_after", "tenant")
    list_filter = ("tenant", "reason", "direction")


class TransferItemInline(admin.TabularInline):
    model = StockTransferItem
    extra = 0
    raw_id_fields = ("product",)
    exclude = ("tenant", "created_by", "updated_by")


@admin.register(StockTransfer)
class StockTransferAdmin(TenantAdmin):
    list_display = ("code", "from_warehouse", "to_warehouse", "status", "tenant")
    list_filter = ("tenant", "status")
    inlines = [TransferItemInline]


class CountItemInline(admin.TabularInline):
    model = InventoryCountItem
    extra = 0
    raw_id_fields = ("product",)
    exclude = ("tenant", "created_by", "updated_by")


@admin.register(InventoryCount)
class InventoryCountAdmin(TenantAdmin):
    list_display = ("code", "warehouse", "scope", "status", "tenant")
    list_filter = ("tenant", "status")
    inlines = [CountItemInline]
