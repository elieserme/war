from fiscal.documents import urlpatterns as documents
from fiscal.views import urlpatterns as settings

urlpatterns = settings + documents
