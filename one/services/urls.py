from django.urls import path

from services.attachments import AttachmentItem, Attachments
from services.views import urlpatterns as orders

urlpatterns = [
    path("v1/service-orders/<str:id>/attachments", Attachments.as_view()),
    path("v1/service-orders/<str:id>/attachments/<str:attachment_id>", AttachmentItem.as_view()),
    *orders,
]

__all__ = ["urlpatterns"]
