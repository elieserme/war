from django.contrib import admin

from core.admin import TenantAdmin
from finance.models import CostCenter, FinancialAccount, FinancialCategory


@admin.register(CostCenter)
class CostCenterAdmin(TenantAdmin):
    list_display = ("code", "name", "tenant", "active")
    search_fields = ("code", "name")


@admin.register(FinancialAccount)
class FinancialAccountAdmin(TenantAdmin):
    list_display = ("name", "kind", "current_balance", "tenant", "active")
    list_filter = ("tenant", "kind")
    search_fields = ("name", "bank_name")
    raw_id_fields = ("store",)


@admin.register(FinancialCategory)
class FinancialCategoryAdmin(TenantAdmin):
    list_display = ("code", "name", "kind", "dre_group", "tenant", "is_system")
    list_filter = ("tenant", "kind", "dre_group")
    search_fields = ("code", "name")
    raw_id_fields = ("parent",)


from finance.models import (  # noqa: E402
    CashSession,
    FinancialInstallment,
    FinancialTitle,
    FinancialTransaction,
    FinancialTransfer,
)


class InstallmentInline(admin.TabularInline):
    model = FinancialInstallment
    extra = 0
    raw_id_fields = ("payment_method",)
    exclude = ("tenant", "created_by", "updated_by")


@admin.register(FinancialTitle)
class FinancialTitleAdmin(TenantAdmin):
    list_display = ("code", "kind", "description", "total_amount", "paid_amount", "status", "tenant")
    list_filter = ("tenant", "kind", "status", "source_type")
    search_fields = ("code", "description", "document_number")
    raw_id_fields = ("partner", "category", "cost_center", "store")
    inlines = [InstallmentInline]


@admin.register(FinancialTransfer)
class FinancialTransferAdmin(TenantAdmin):
    list_display = ("from_account", "to_account", "amount", "transfer_date", "tenant")
    raw_id_fields = ("from_account", "to_account")


@admin.register(CashSession)
class CashSessionAdmin(TenantAdmin):
    list_display = ("store", "operator", "status", "opened_at", "closed_at", "tenant")
    list_filter = ("tenant", "status")
    raw_id_fields = ("store", "financial_account", "operator")


@admin.register(FinancialTransaction)
class FinancialTransactionAdmin(admin.ModelAdmin):
    """Read only: a transaction is never changed, only reversed through the API"""

    list_display = ("transaction_date", "account", "direction", "amount", "kind", "description", "tenant")
    list_filter = ("tenant", "kind", "direction")
    search_fields = ("description",)

    def has_add_permission(self, request):
        return False

    def has_change_permission(self, request, obj=None):
        return False

    def has_delete_permission(self, request, obj=None):
        return False
