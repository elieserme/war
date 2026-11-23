from fiscal.documents import urlpatterns as documents
from fiscal.nfe import urlpatterns as nfe
from fiscal.views import urlpatterns as settings

urlpatterns = settings + documents + nfe
