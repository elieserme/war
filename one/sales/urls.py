from sales import cash, views

urlpatterns = [*views.urlpatterns, *cash.urlpatterns]
