"""The billing in the Django admin, read by the operators (the changes go through /v1/platform)"""

from django.contrib import admin

from billing import models


@admin.register(models.Plan)
class PlanAdmin(admin.ModelAdmin):
    list_display = (
        "code",
        "name",
        "price",
        "max_users",
        "max_stores",
        "max_fiscal_documents",
        "active",
        "public",
        "is_default",
    )


@admin.register(models.Subscription)
class SubscriptionAdmin(admin.ModelAdmin):
    list_display = ("company", "plan", "status", "trial_ends_at", "period_end", "last_paid_at")
    list_filter = ("status",)
    search_fields = ("company__id", "company__trade_name")


@admin.register(models.Invoice)
class InvoiceAdmin(admin.ModelAdmin):
    list_display = ("number", "company_name", "status", "total", "due_at", "paid_at", "payment_method")
    list_filter = ("status",)
    search_fields = ("company_id", "company_name", "number")


@admin.register(models.PaymentEvent)
class PaymentEventAdmin(admin.ModelAdmin):
    list_display = ("provider", "external_id", "topic", "received_at", "processed_at")
