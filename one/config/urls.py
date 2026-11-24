from django.contrib import admin
from django.urls import include, path, re_path

from core import views

urlpatterns = [
    path("health", views.Ready.as_view()),
    path("health/live", views.Live.as_view()),
    path("health/ready", views.Ready.as_view()),
    path("django-admin/", admin.site.urls),
    path("", include("accounts.urls")),
    path("", include("registers.urls")),
    path("", include("finance.urls")),
    path("", include("stock.urls")),
    path("", include("sales.urls")),
    path("", include("purchases.urls")),
    path("", include("services.urls")),
    path("", include("reports.urls")),
    path("", include("billing.urls")),
    path("", include("operators.urls")),
    path("", include("support.urls")),
    path("", include("fiscal.urls")),
    path("", include("core.lookups")),
    path("", include("core.sync")),
    path("", include("core.openapi")),
    re_path(r"^.*$", views.not_found),
]
