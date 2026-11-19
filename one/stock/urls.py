from stock import documents, views

urlpatterns = [*views.urlpatterns, *documents.urlpatterns]
