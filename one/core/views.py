"""Health (the container's checks) and the answers of the routing"""

import base64
from functools import cache
from pathlib import Path

from django.contrib.contenttypes.models import ContentType
from django.http import HttpResponse
from django.template.loader import render_to_string

from core import problems
from core.http import json_response
from core.resources import View

BRAND = Path(__file__).parent / "static_brand"


class Live(View):
    def get(self, request):
        return json_response({"status": "UP", "checks": []})


class Ready(View):
    def get(self, request):
        status, code = "UP", 200
        try:
            ContentType.objects.only("id").first()
        except Exception:
            status, code = "DOWN", 503
        return json_response(
            {"status": status, "checks": [{"name": "Database connections health check", "status": status}]}, code
        )


@cache
def _brand() -> tuple[str, str]:
    logo = (BRAND / "brand-logo.svg").read_text()
    favicon = "data:image/svg+xml;base64," + base64.b64encode((BRAND / "brand-favicon.svg").read_bytes()).decode()
    return logo, favicon


def wants_page(request) -> bool:
    return request.method in ("GET", "HEAD") and "text/html" in request.headers.get("Accept", "")


def not_found_page(request) -> HttpResponse:
    """The 404 of an address asked by a browser: a page with the address and the request id"""
    logo, favicon = _brand()
    page = render_to_string(
        "notfound.html",
        {"path": request.path, "request_id": problems.request_id_of(request), "logo": logo, "favicon": favicon},
    )
    response = HttpResponse(
        "" if request.method == "HEAD" else page, status=404, content_type="text/html; charset=utf-8"
    )
    response["Cache-Control"] = "no-store"
    return response


def not_found(request, *args, **kwargs) -> HttpResponse:
    """Any address the API does not have"""
    if wants_page(request):
        return not_found_page(request)
    return problems.not_found().response(problems.request_id_of(request))
