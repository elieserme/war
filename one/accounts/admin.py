from django.contrib import admin
from django.contrib.auth.admin import UserAdmin as BaseUserAdmin
from reversion_compare.admin import CompareVersionAdmin

from accounts.models import Company, Invitation, Membership, RefreshToken, Role, User
from core.admin import TenantAdmin


@admin.register(Company)
class CompanyAdmin(CompareVersionAdmin):
    list_display = ("id", "trade_name", "legal_name", "status", "created_at")
    list_filter = ("status", "tax_regime")
    search_fields = ("id", "trade_name", "legal_name")


@admin.register(User)
class UserAdmin(CompareVersionAdmin, BaseUserAdmin):
    ordering = ("email",)
    list_display = ("email", "name", "is_staff", "is_active", "blocked_at")
    list_filter = ("is_staff", "is_superuser", "is_active")
    search_fields = ("email", "name")
    readonly_fields = ("id", "last_login", "created_at", "updated_at", "password_changed_at")
    fieldsets = (
        (None, {"fields": ("id", "email", "password")}),
        ("Pessoa", {"fields": ("name", "phone", "locale", "avatar_path", "last_tenant")}),
        ("Bloqueio", {"fields": ("failed_login_count", "locked_until", "blocked_at", "blocked_reason")}),
        ("Operador", {"fields": ("is_active", "is_staff", "is_superuser", "groups", "user_permissions")}),
        ("Datas", {"fields": ("last_login", "created_at", "updated_at", "password_changed_at")}),
    )
    add_fieldsets = ((None, {"classes": ("wide",), "fields": ("email", "name", "password1", "password2")}),)
    filter_horizontal = ("groups", "user_permissions")


@admin.register(Role)
class RoleAdmin(TenantAdmin):
    list_display = ("code", "name", "tenant", "is_system")
    search_fields = ("code", "name")


class MembershipRoleInline(admin.TabularInline):
    model = Membership.roles.through
    extra = 0
    raw_id_fields = ("role",)


class MembershipStoreInline(admin.TabularInline):
    model = Membership.stores.through
    extra = 0
    raw_id_fields = ("store",)


@admin.register(Membership)
class MembershipAdmin(TenantAdmin):
    list_display = ("user", "tenant", "status", "is_owner", "joined_at")
    list_select_related = ("tenant", "user")
    search_fields = ("user__email", "user__name")
    raw_id_fields = ("user", "default_store")
    inlines = (MembershipRoleInline, MembershipStoreInline)


@admin.register(Invitation)
class InvitationAdmin(admin.ModelAdmin):
    list_display = ("email", "company", "status", "expires_at", "created_at")
    list_filter = ("status",)
    search_fields = ("email",)
    exclude = ("token_hash",)


@admin.register(RefreshToken)
class RefreshTokenAdmin(admin.ModelAdmin):
    list_display = ("user", "company", "family_id", "created_at", "expires_at", "revoked_at")
    search_fields = ("user__email",)
    exclude = ("token_hash",)
    raw_id_fields = ("user", "company")

    def has_add_permission(self, request):
        return False
