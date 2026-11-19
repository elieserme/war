"""
The JSON of the API: decimals as strings with the scale of their field ("12.5000"), instants as
Java's Instant.toString ("2026-10-24T15:09:34.338Z"), dates as "2026-10-24", UUIDs as text. The
views build plain dicts and lists in camelCase; this is the only encoder.
"""

import json
from datetime import UTC, date, datetime
from decimal import Decimal
from uuid import UUID

from djmoney.money import Money
from rest_framework import parsers, renderers


def instant(value: datetime) -> str:
    """Java's Instant.toString: UTC, the fraction in groups of 3 digits, none when zero"""
    value = value.astimezone(UTC)
    base = value.strftime("%Y-%m-%dT%H:%M:%S")
    micros = value.microsecond
    if micros == 0:
        return base + "Z"
    if micros % 1000 == 0:
        return f"{base}.{micros // 1000:03d}Z"
    return f"{base}.{micros:06d}Z"


def scaled(value: Decimal | Money | None, scale: int) -> str | None:
    """The decimal with the scale of its column, rounded half to even"""
    if value is None:
        return None
    if isinstance(value, Money):
        value = value.amount
    return str(Decimal(value).quantize(Decimal(1).scaleb(-scale)))


def default(value):
    if isinstance(value, datetime):
        return instant(value)
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, Decimal):
        return format(value, "f")
    if isinstance(value, Money):
        return format(value.amount, "f")
    if isinstance(value, UUID):
        return str(value)
    if isinstance(value, set | frozenset | tuple):
        return list(value)
    raise TypeError(f"not JSON: {type(value).__name__}")


def dumps(value) -> bytes:
    return json.dumps(value, default=default, ensure_ascii=False, separators=(",", ":")).encode()


class JSONRenderer(renderers.BaseRenderer):
    media_type = "application/json"
    format = "json"
    charset = None

    def render(self, data, accepted_media_type=None, renderer_context=None):
        if data is None:
            return b""
        return dumps(data)


class JSONParser(parsers.BaseParser):
    """The body as parsed JSON; malformed → 400 bad_request (docs/02 §8.2)"""

    media_type = "application/json"

    def parse(self, stream, media_type=None, parser_context=None):
        raw = stream.read() if stream else b""
        if not raw.strip():
            return None
        try:
            return json.loads(raw, parse_float=Decimal)
        except ValueError:
            from core import problems

            raise problems.bad_request("JSON inválido.") from None
