"""
The filters, the search and the sort of the lists (docs/02 §8.1), on the ORM:

  ?name=x           eq (texts ignore case)
  ?name:op=x        text: eq ne contains ncontains startswith endswith in null nnull
                    value (bool, UUID, numbers, dates, instants): eq ne in null nnull,
                    and gt gte lt lte for numbers, dates and instants
  ?q=text           the search fields, ignoring case and accents (unaccent)
  ?sort=a,-b        then by id

A parameter repeated is ANDed (in takes them all as the list). A filter on an unknown field
or with an unknown operator is 400 "Filtro inválido"; a value that does not parse, 400 "Valor
inválido no filtro".
"""

import contextlib
from dataclasses import dataclass
from datetime import UTC, datetime

from django.db.models import CharField, Q, TextField
from django.db.models.functions import Lower

from core import problems
from core.ids import parse_uuid
from core.spec import Kind, parse_date, read_kind

CharField.register_lookup(Lower)
TextField.register_lookup(Lower)

RESERVED = ("page", "size", "sort", "q")


@dataclass(frozen=True)
class Column:
    name: str  # JSON name
    attr: str  # ORM path
    kind: Kind
    nullable: bool = True


def invalid_filter(key: str) -> problems.Problem:
    return problems.bad_request(f"Filtro inválido: '{key}'.")


def bad_value(key: str, value: str) -> problems.Problem:
    return problems.bad_request(f"Valor inválido no filtro '{key}': '{value}'.")


def _grouped(params: list[tuple[str, str]]) -> list[tuple[str, list[str]]]:
    groups: dict[str, list[str]] = {}
    for key, value in params:
        groups.setdefault(key, []).append(value)
    return list(groups.items())


def _find(columns: list[Column], name: str) -> Column | None:
    return next((c for c in columns if c.name == name and not c.kind.is_list), None)


def _parse(kind: Kind, value: str, key: str):
    match kind:
        case Kind.BOOL:
            parsed = {"true": True, "false": False}.get(value.lower())
            ok = parsed is not None
        case Kind.UUID:
            parsed = parse_uuid(value)
            ok = parsed is not None
        case Kind.SMALLINT | Kind.INT | Kind.BIGINT:
            try:
                parsed, ok = int(value), True
            except ValueError:
                parsed, ok = None, False
        case Kind.DECIMAL:
            parsed, ok = read_kind(Kind.DECIMAL, value)
        case Kind.DATE:
            parsed = parse_date(value)
            ok = parsed is not None
        case Kind.INSTANT:
            parsed, ok = None, False
            if value.endswith("Z"):
                with contextlib.suppress(ValueError):
                    parsed, ok = datetime.fromisoformat(value).astimezone(UTC), True
        case _:
            raise invalid_filter(key)
    if not ok:
        raise bad_value(key, value)
    return parsed


def _text(column: Column, op: str, values: list[str], key: str) -> Q:
    a = column.attr
    if op == "null":
        return Q(**{f"{a}__isnull": True}) | Q(**{a: ""})
    if op == "nnull":
        return Q(**{f"{a}__isnull": False}) & ~Q(**{a: ""})
    if op == "in":
        return Q(**{f"{a}__lower__in": [v.lower() for v in values]})
    lookups = {
        "eq": "iexact",
        "ne": "iexact",
        "contains": "icontains",
        "ncontains": "icontains",
        "startswith": "istartswith",
        "endswith": "iendswith",
    }
    if op not in lookups:
        raise invalid_filter(key)
    q = Q()
    for value in values:
        condition = Q(**{f"{a}__{lookups[op]}": value})
        if op in ("ne", "ncontains"):
            condition = Q(**{f"{a}__isnull": True}) | ~condition
        q &= condition
    return q


def _value(column: Column, op: str, values: list[str], key: str) -> Q:
    a = column.attr
    ordered = column.kind not in (Kind.BOOL, Kind.UUID)
    if op == "null":
        return Q(**{f"{a}__isnull": True}) if column.nullable else Q(pk__in=[])
    if op == "nnull":
        return Q(**{f"{a}__isnull": False}) if column.nullable else Q()
    if op == "in":
        return Q(**{f"{a}__in": [_parse(column.kind, v, key) for v in values]})
    if op in ("gt", "gte", "lt", "lte"):
        if not ordered:
            raise invalid_filter(key)
    elif op not in ("eq", "ne"):
        raise invalid_filter(key)
    q = Q()
    for text in values:
        value = _parse(column.kind, text, key)
        if op == "eq":
            q &= Q(**{a: value})
        elif op == "ne":
            condition = ~Q(**{a: value})
            q &= (Q(**{f"{a}__isnull": True}) | condition) if column.nullable else condition
        else:
            q &= Q(**{f"{a}__{op}": value})
    return q


def apply_filters(queryset, columns: list[Column], params, extra=(), search: list[str] = ()):
    """The queryset with the filters and the search of the query parameters"""
    for key, values in _grouped(params):
        if key in RESERVED or key in extra:
            continue
        name, sep, op = key.partition(":")
        if not sep:
            op = "eq"
        column = _find(columns, name)
        if column is None:
            raise invalid_filter(key)
        if column.kind == Kind.TEXT:
            queryset = queryset.filter(_text(column, op, values, key))
        else:
            queryset = queryset.filter(_value(column, op, values, key))
    text = next((v for k, v in params if k == "q"), None)
    if text is not None and text.strip() and search:
        condition = Q()
        for attr in search:
            condition |= Q(**{f"{attr}__unaccent__icontains": text.strip()})
        queryset = queryset.filter(condition)
    return queryset


def order_by(columns: list[Column], params, id_attr: str = "id") -> list[str]:
    parts = []
    for key, value in params:
        if key != "sort":
            continue
        for part in value.split(","):
            name = part.strip()
            if not name:
                continue
            descending = name.startswith("-")
            column = _find(columns, name.removeprefix("-"))
            if column is None:
                raise problems.bad_request(f"Ordenação inválida: '{value}'.")
            parts.append(("-" if descending else "") + column.attr)
    parts.append(id_attr)
    return parts
