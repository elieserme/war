"""
The request id (X-Request-Id on every answer and in every problem) and the Host check
(API_DOMAIN → 403 forbidden_host), outermost, as in docs/02 §3.
"""

import re
import uuid

from django.conf import settings

from core import problems

SAFE_ID = re.compile(r"[A-Za-z0-9._-]{1,64}")


class RequestIdMiddleware:
    def __init__(self, get_response):
        self.get_response = get_response

    def __call__(self, request):
        given = request.headers.get("X-Request-Id", "")
        request.request_id = given if SAFE_ID.fullmatch(given) else str(uuid.uuid4())
        response = self.get_response(request)
        response["X-Request-Id"] = request.request_id
        return response


class DomainMiddleware:
    """With API_DOMAIN set, any other Host is 403 forbidden_host (case, port and the final dot
    ignored; no subdomains); /health* stays open for the container's healthcheck"""

    def __init__(self, get_response):
        self.get_response = get_response

    def __call__(self, request):
        if settings.API_DOMAIN and not request.path.startswith("/health"):
            host = request.META.get("HTTP_HOST", "").lower()
            host = re.sub(r":\d+$", "", host).rstrip(".")
            if host not in settings.API_DOMAIN:
                return problems.forbidden("forbidden_host", "Domínio não permitido.").response(request.request_id)
        return self.get_response(request)


class BodySizeMiddleware:
    """A body above MAX_BODY_BYTES is 413 payload_too_large before it is read"""

    def __init__(self, get_response):
        self.get_response = get_response

    def __call__(self, request):
        try:
            length = int(request.META.get("CONTENT_LENGTH") or 0)
        except ValueError:
            length = 0
        if length > settings.MAX_BODY_BYTES:
            return problems.too_large().response(request.request_id)
        return self.get_response(request)


class ProblemMiddleware:
    """A failure outside the views of DRF answers its problem too"""

    def __init__(self, get_response):
        self.get_response = get_response

    def __call__(self, request):
        return self.get_response(request)

    def process_exception(self, request, exception):
        return problems.respond(request, exception)
