from reports import dashboard, views

urlpatterns = [*views.urlpatterns, *dashboard.urlpatterns]
