from django.contrib import admin

from core.admin import TenantAdmin
from registers.models import (
    Brand,
    BrandModel,
    Color,
    Partner,
    PartnerAddress,
    PartnerContact,
    PaymentMethod,
    PaymentTerm,
    Product,
    ProductCategory,
    ProductImage,
    Store,
    Unit,
    Warehouse,
)


class BrandModelInline(admin.TabularInline):
    model = BrandModel
    extra = 0
    fields = ("name",)


@admin.register(Store)
class StoreAdmin(TenantAdmin):
    list_display = ("name", "tenant")
    search_fields = ("name",)


@admin.register(Unit)
class UnitAdmin(TenantAdmin):
    list_display = ("code", "description", "tenant")
    search_fields = ("code", "description")


@admin.register(Brand)
class BrandAdmin(TenantAdmin):
    list_display = ("name", "tenant")
    search_fields = ("name",)
    inlines = (BrandModelInline,)


@admin.register(Color)
class ColorAdmin(TenantAdmin):
    list_display = ("name", "rgb", "tenant")
    search_fields = ("name",)


@admin.register(Warehouse)
class WarehouseAdmin(TenantAdmin):
    list_display = ("code", "name", "store", "is_default", "tenant")
    search_fields = ("code", "name")
    raw_id_fields = ("store",)


@admin.register(ProductCategory)
class ProductCategoryAdmin(TenantAdmin):
    list_display = ("name", "slug", "parent", "tenant", "active")
    search_fields = ("name", "slug")
    raw_id_fields = ("parent",)


class ProductImageInline(admin.TabularInline):
    model = ProductImage
    extra = 0
    fields = ("path", "alt_text", "sort_order")


@admin.register(Product)
class ProductAdmin(TenantAdmin):
    list_display = ("sku", "name", "kind", "sale_price", "tenant", "active")
    list_filter = ("tenant", "kind", "active")
    search_fields = ("sku", "name", "barcode")
    raw_id_fields = ("category", "brand", "unit")
    inlines = (ProductImageInline,)


@admin.register(PaymentMethod)
class PaymentMethodAdmin(TenantAdmin):
    list_display = ("name", "kind", "tenant", "active")
    raw_id_fields = ("financial_account",)


@admin.register(PaymentTerm)
class PaymentTermAdmin(TenantAdmin):
    list_display = ("name", "tenant", "active")


class PartnerAddressInline(admin.StackedInline):
    model = PartnerAddress
    extra = 0
    exclude = ("tenant", "created_at", "created_by", "updated_at", "updated_by")


class PartnerContactInline(admin.TabularInline):
    model = PartnerContact
    extra = 0
    fields = ("name", "role", "email", "phone")


@admin.register(Partner)
class PartnerAdmin(TenantAdmin):
    list_display = ("name", "document", "is_customer", "is_supplier", "tenant", "active")
    list_filter = ("tenant", "is_customer", "is_supplier", "person_type")
    search_fields = ("name", "trade_name", "document", "email")
    raw_id_fields = ("default_payment_term",)
    inlines = (PartnerAddressInline, PartnerContactInline)
