"""
What the views share (docs/02 §8): the origin of a request (its URL behind the proxy and its
query parameters in order), paging with Link and X-Total-Count, the JSON body, and the answers.
"""

from dataclasses import dataclass, field
from urllib.parse import quote, unquote_plus

from django.http import HttpResponse
from rest_framework.request import Request

from core import problems
from core.json import dumps


@dataclass
class Origin:
    scheme: str
    host: str
    path: str
    params: list[tuple[str, str]] = field(default_factory=list)

    @property
    def base(self) -> str:
        return f"{self.scheme}://{self.host}"

    @property
    def url(self) -> str:
        return self.base + self.path

    def param(self, name: str) -> str | None:
        return next((v for k, v in self.params if k == name), None)

    def values(self, name: str) -> list[str]:
        return [v for k, v in self.params if k == name]

    def filled(self, name: str) -> str | None:
        value = self.param(name)
        return value if value is not None and value.strip() else None


def origin_of(request) -> Origin:
    def header(name: str) -> str:
        return request.headers.get(name, "").split(",")[0].strip()

    scheme = header("X-Forwarded-Proto") or ("https" if request.is_secure() else "http")
    host = header("X-Forwarded-Host") or request.META.get("HTTP_HOST", "") or "localhost"
    params = []
    for part in request.META.get("QUERY_STRING", "").split("&"):
        if not part:
            continue
        key, _, value = part.partition("=")
        try:
            params.append((unquote_plus(key, errors="strict"), unquote_plus(value, errors="strict")))
        except UnicodeDecodeError:
            continue
    return Origin(scheme, host, request.path, params)


def paging(origin: Origin) -> tuple[int, int]:
    def read(name: str, fallback: int) -> int:
        text = origin.param(name)
        if text is None or text == "":
            return fallback
        try:
            n = int(text)
        except ValueError:
            raise problems.bad_request("page ou size inválido.") from None
        if not -(2**31) <= n < 2**31:
            raise problems.bad_request("page ou size inválido.")
        return n

    page, size = read("page", 0), read("size", 20)
    if page < 0 or size < 1:
        raise problems.bad_request("page ou size inválido.")
    return page, size


def _escape(text: str) -> str:
    """Uri.EscapeDataString: everything but the unreserved characters"""
    return quote(text, safe="-_.~")


def _link(origin: Origin, page: int, size: int, rel: str) -> str:
    parts = [f"{_escape(k)}={_escape(v)}" for k, v in origin.params if k not in ("page", "size")]
    parts.append(f"page={page}&size={size}")
    return f'<{origin.url}?{"&".join(parts)}>; rel="{rel}"'


def json_response(value, status: int = 200) -> HttpResponse:
    return HttpResponse(dumps(value), status=status, content_type="application/json")


def ok(value) -> HttpResponse:
    return json_response(value)


def created(value, location: str) -> HttpResponse:
    response = json_response(value, 201)
    response["Location"] = location
    return response


def no_content() -> HttpResponse:
    return HttpResponse(status=204)


def page_response(origin: Origin, items: list, page: int, size: int, total: int) -> HttpResponse:
    last = max((total - 1) // size, 0)
    links = [_link(origin, 0, size, "first"), _link(origin, last, size, "last")]
    if page > 0:
        links.append(_link(origin, min(page - 1, last), size, "previous"))
    if page < last:
        links.append(_link(origin, page + 1, size, "next"))
    response = json_response(items)
    response["Link"] = ", ".join(links)
    response["X-Total-Count"] = str(total)
    return response


def body_of(request: Request):
    """The JSON body: None when empty; 415 for another content type, 400 when it does not parse"""
    raw = request._request.body if hasattr(request, "_request") else request.body
    if not raw.strip():
        return None
    kind = request.content_type.lower() if request.content_type else ""
    if kind and not kind.startswith("application/json") and "+json" not in kind:
        raise problems.unsupported_media_type()
    import json
    from decimal import Decimal

    try:
        return json.loads(raw, parse_float=Decimal)
    except ValueError as error:
        raise problems.bad_request(f"JSON inválido: {error}.") from None


def required(body, name: str = "request"):
    """The body, or 422 naming it as the parameter of the Java API"""
    if body is None:
        raise problems.invalid(name, "não deve ser nulo")
    if not isinstance(body, dict):
        raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
    return body


def optional_object(body) -> dict:
    if body is None:
        return {}
    if not isinstance(body, dict):
        raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
    return body


def value_of(body: dict, name: str, kind: type | tuple, described: str, prefix: str = ""):
    """A value of a hand-written body: None when absent or null, 400 when of another type"""
    value = body.get(name)
    if value is None:
        return None
    if isinstance(value, bool) and kind is not bool:
        raise problems.bad_request(f"JSON inválido: o valor de '{prefix}{name}' deve ser {described}.")
    if not isinstance(value, kind):
        raise problems.bad_request(f"JSON inválido: o valor de '{prefix}{name}' deve ser {described}.")
    return value


def text_of(body: dict, name: str, prefix: str = "") -> str | None:
    return value_of(body, name, str, "um texto", prefix)


def bool_of(body: dict, name: str, prefix: str = "") -> bool | None:
    return value_of(body, name, bool, "true ou false", prefix)


def created_json(value) -> HttpResponse:
    """201 without a Location (an answer that is not a resource of its own)"""
    return json_response(value, 201)


def uuid_param(origin: Origin, name: str):
    """A UUID query parameter; None when absent or blank, 400 when it is not one"""
    from core.ids import parse_uuid

    text = origin.filled(name)
    if text is None:
        return None
    parsed = parse_uuid(text.strip())
    if parsed is None:
        raise problems.bad_request(f"Valor inválido no filtro '{name}'.")
    return parsed


def date_param(origin: Origin, name: str):
    """A yyyy-MM-dd query parameter; None when absent or blank, 400 when it is not one"""
    from core.spec import parse_date

    text = origin.filled(name)
    if text is None:
        return None
    parsed = parse_date(text)
    if parsed is None:
        raise problems.bad_request(f"Valor inválido no filtro '{name}'.")
    return parsed


def flag(origin: Origin, name: str) -> bool:
    """true (in any case) or not"""
    return (origin.param(name) or "").lower() == "true"


def text_param(origin: Origin, name: str) -> str:
    """The parameter, '' when absent or blank"""
    return origin.filled(name) or ""
