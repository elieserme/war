from sales import cash, contracts, views

urlpatterns = [*views.urlpatterns, *cash.urlpatterns, *contracts.urlpatterns]
