"""
The reports (docs/04 §12.2, docs/02 §17), as the Go API's reports/reports.go: the catalog of what
the user may emit, and each report in JSON, CSV or PDF from the same query. Every query is of the
company of the caller (Context.tenant) and goes through the ORM.

A row is a dict of the values by key, in the order of the columns ("group" for the group of a
row). A value is None, str, int, Decimal, date, datetime (an instant), UUID or bool.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import UTC, date, datetime, timedelta, timezone
from decimal import ROUND_HALF_UP, Decimal, InvalidOperation
from typing import Any
from uuid import UUID

from core import enums, problems
from core.json import instant
from core.text import sao_paulo_today, start_of_day

# The period of dateFrom and dateTo (docs/04 §12.2)
MAX_PERIOD_DAYS = 366
SAO_PAULO = timezone(timedelta(hours=-3), "BRT")
HUNDRED = Decimal(100)

TEXT, MONEY, QUANTITY, PERCENT, INTEGER, DATE, DATETIME = (
    "text",
    "money",
    "quantity",
    "percent",
    "integer",
    "date",
    "datetime",
)


@dataclass(frozen=True)
class Column:
    """A column of the rows: key of the row, label for the CSV and the screens, type for the
    formatting, and whether it is summed (by group and in the total)"""

    key: str
    label: str
    kind: str = TEXT
    sum: bool = False

    def json(self) -> dict:
        return {"key": self.key, "label": self.label, "type": self.kind, "sum": self.sum}


def col(key: str, label: str) -> Column:
    return Column(key, label)


def typed(key: str, label: str, kind: str) -> Column:
    return Column(key, label, kind)


def money(key: str, label: str) -> Column:
    return Column(key, label, MONEY, True)


def summed(key: str, label: str, kind: str) -> Column:
    return Column(key, label, kind, True)


@dataclass(frozen=True)
class Param:
    name: str
    label: str
    kind: str  # date, month, uuid, enum, boolean, decimal
    required: bool = False
    default: str | None = None
    # The allowed values of an enum: listed, or those of an enum of /v1/enums
    choices: tuple = ()
    enum: str = ""

    def values(self) -> list[str] | None:
        if self.enum:
            return enums.values(self.enum)
        return list(self.choices) if self.choices else None

    def json(self) -> dict:
        return {
            "name": self.name,
            "label": self.label,
            "type": self.kind,
            "required": self.required,
            "defaultValue": self.default,
            "values": self.values(),
        }


def of(name: str, label: str, kind: str) -> Param:
    return Param(name, label, kind)


def need(name: str, label: str, kind: str) -> Param:
    return Param(name, label, kind, required=True)


def choice(name: str, label: str, default: str, *values: str) -> Param:
    return Param(name, label, "enum", default=default, choices=values)


def listed(name: str, label: str, required: bool, *values: str) -> Param:
    return Param(name, label, "enum", required=required, choices=values)


def flag(name: str, label: str, default: bool) -> Param:
    return Param(name, label, "boolean", default="true" if default else "false")


def number(name: str, label: str, default: str) -> Param:
    return Param(name, label, "decimal", default=default)


def enumerated(name: str, label: str, required: bool, enum: str) -> Param:
    return Param(name, label, "enum", required=required, enum=enum)


@dataclass
class Data:
    """The result: the visible columns (without the cost columns when the user cannot see them),
    the rows, and the lines after the totals"""

    columns: list[Column]
    rows: list[dict]
    notes: list[str] = field(default_factory=list)


def without(columns: list[Column], *keys: str) -> list[Column]:
    return [c for c in columns if c.key not in keys]


@dataclass(frozen=True)
class Access:
    """Who may emit a report: the permission, the permission and products.view_cost (all cost),
    or the operators of a cash session (or cash_sessions.read_all)"""

    permission: str = ""
    with_cost: bool = False
    cash_session: bool = False


@dataclass
class Report:
    """A report of docs/04 §12.2: its catalog entry (parameters, columns, orientation of the PDF)
    and the query that the three formats share (docs/02 §17.1)"""

    id: str
    title: str
    description: str
    file_name: str
    access: Access
    columns: list[Column]
    params: list[Param]
    query: Any
    landscape: bool = False
    # The label of the groups, when the rows carry "group" (a header and subtotals in the PDF)
    group: str = ""

    def permission(self) -> str | None:
        return None if self.access.cash_session else self.access.permission

    def allowed(self, caller) -> bool:
        if self.access.cash_session:
            return caller.can("cash_sessions.read_all") or caller.can("cash_sessions.open")
        if self.access.with_cost:
            return caller.can(self.access.permission) and caller.can("products.view_cost")
        return caller.can(self.access.permission)

    def entry(self) -> dict:
        return {
            "id": self.id,
            "title": self.title,
            "description": self.description,
            "permission": self.permission(),
            "orientation": "landscape" if self.landscape else "portrait",
            "params": [p.json() for p in self.params],
            "columns": [c.json() for c in self.columns],
            "formats": ["json", "csv", "pdf"],
        }


class Context:
    """The validated parameters, the user and the filters as text (docs/02 §17.2)"""

    def __init__(self, caller, tenant: str, values: dict):
        self.caller = caller
        self.tenant = tenant
        self.values = values
        self.filters: list[str] = []
        self.names: dict[UUID, str] = {}

    def date(self, name: str) -> date | None:
        value = self.values.get(name)
        return value if isinstance(value, date) else None

    def uuid(self, name: str) -> UUID | None:
        value = self.values.get(name)
        return value if isinstance(value, UUID) else None

    def string(self, name: str) -> str | None:
        value = self.values.get(name)
        return value if isinstance(value, str) else None

    def string_or(self, name: str, fallback: str) -> str:
        return self.string(name) or fallback

    def flag(self, name: str) -> bool:
        return self.values.get(name) is True

    def decimal(self, name: str) -> Decimal:
        value = self.values.get(name)
        return value if isinstance(value, Decimal) else Decimal(0)

    def can(self, permission: str) -> bool:
        return self.caller.can(permission)

    @property
    def user_id(self) -> UUID:
        return self.caller.user_id

    def start(self) -> datetime:
        """dateFrom as an instant of the company: the start of the day"""
        return start_of_day(self.date("dateFrom") or sao_paulo_today())

    def end(self) -> datetime:
        """The start of the day after dateTo"""
        return start_of_day((self.date("dateTo") or sao_paulo_today()) + timedelta(days=1))

    def filter(self, label: str, value: str | None) -> None:
        """A filter shown in the PDF header, when it has a value"""
        if value is not None and value.strip():
            self.filters.append(f"{label}: {value}")

    def name_of(self, model, param: str, attr: str = "name") -> str | None:
        """The name of the row of the parameter, for the filters; 422 when it does not exist"""
        id_ = self.uuid(param)
        if id_ is None:
            return None
        found = model.objects.of(self.tenant).filter(id=id_).values_list(attr, flat=True)
        if not found:
            raise problems.invalid(param, "Registro não encontrado.")
        return found[0]

    def user_name(self, id_) -> str | None:
        """The name of a user, looked up once each"""
        if id_ is None:
            return None
        if id_ not in self.names:
            from accounts.models import User

            name = User.objects.filter(id=id_).values_list("name", flat=True).first()
            self.names[id_] = name if name is not None else str(id_)
        return self.names[id_]

    def categories(self) -> list[UUID] | None:
        """The category of the parameter and its subcategories"""
        id_ = self.uuid("categoryId")
        if id_ is None:
            return None
        from registers.models import ProductCategory

        found, level = [id_], [id_]
        while level:
            level = list(
                ProductCategory.objects.of(self.tenant).filter(parent_id__in=level).values_list("id", flat=True)
            )
            level = [each for each in level if each not in found]
            found.extend(level)
        return found


def round_to(value, places: int) -> Decimal:
    return Decimal(value).quantize(Decimal(1).scaleb(-places), rounding=ROUND_HALF_UP)


def div_round(a: Decimal, b: Decimal, places: int) -> Decimal:
    return round_to(a / b, places)


def number_of(value) -> Decimal | None:
    """A number (decimal or integer), for the sums"""
    if isinstance(value, bool):
        return None
    if isinstance(value, Decimal):
        return value
    if isinstance(value, int):
        return Decimal(value)
    return None


def plain(value: Decimal) -> str:
    return format(value, "f")


def cell_json(value):
    if isinstance(value, Decimal):
        return plain(value)
    if isinstance(value, datetime):
        return instant(value)
    if isinstance(value, date):
        return value.isoformat()
    if isinstance(value, UUID):
        return str(value)
    return value


def grouped(value: Decimal, places: int, trim: bool) -> str:
    """1234567.891 → "1.234.567,891" with the places given (rounded half away from zero)"""
    rounded = round_to(value, places)
    text = format(abs(rounded), "f")
    integer, _, fraction = text.partition(".")
    parts = []
    while len(integer) > 3:
        parts.insert(0, integer[-3:])
        integer = integer[:-3]
    parts.insert(0, integer)
    out = ("-" if rounded < 0 else "") + ".".join(parts)
    if trim:
        fraction = fraction.rstrip("0")
    return out + ("," + fraction if fraction else "")


def brl(value: Decimal) -> str:
    """R$ 1.234,56, for the lines of text of the reports"""
    return "R$ " + grouped(value, 2, False)


def cnpj(value: str) -> str:
    """12.345.678/0001-95 (also the alphanumeric CNPJ)"""
    if len(value) != 14:
        return value
    return f"{value[:2]}.{value[2:5]}.{value[5:8]}/{value[8:12]}-{value[12:]}"


def day(value: date) -> str:
    return value.strftime("%d/%m/%Y")


def cell_text(value) -> str:
    """The text of a value in the CSV: a decimal comma, dates as dd/MM/yyyy, as a spreadsheet in
    pt-BR opens them"""
    if value is None:
        return ""
    if isinstance(value, bool):
        return "Sim" if value else "Não"
    if isinstance(value, str):
        return value
    if isinstance(value, int):
        return str(value)
    if isinstance(value, Decimal):
        return plain(value).replace(".", ",")
    if isinstance(value, datetime):
        return value.astimezone(SAO_PAULO).strftime("%d/%m/%Y %H:%M")
    if isinstance(value, date):
        return day(value)
    return str(value)


def format_number(value: Decimal, kind: str) -> str:
    """A number in a PDF cell: R$ #,##0.00, #,##0.00%, #,##0 and #,##0.###"""
    if kind == MONEY:
        return brl(value)
    if kind == PERCENT:
        return grouped(value, 2, False) + "%"
    if kind == INTEGER:
        return grouped(value, 0, False)
    return grouped(value, 3, True)


def format_cell(value, kind: str) -> str:
    if isinstance(value, Decimal):
        return format_number(value, kind)
    if isinstance(value, int) and not isinstance(value, bool):
        return grouped(Decimal(value), 0, False)
    return cell_text(value)


def csv_of(report: Report, data: Data) -> str:
    """The CSV of a report (docs/04 §12.2): ";" separated, UTF-8 with BOM, CRLF"""

    def line(values: list[str]) -> str:
        out = []
        for v in values:
            if any(c in v for c in ';"\n'):
                v = '"' + v.replace('"', '""') + '"'
            out.append(v)
        return ";".join(out) + "\r\n"

    header = ([report.group] if report.group else []) + [c.label for c in data.columns]
    text = ["﻿", line(header)]
    for row in data.rows:
        values = [cell_text(row.get("group"))] if report.group else []
        values += [cell_text(row.get(c.key)) for c in data.columns]
        text.append(line(values))
    return "".join(text)


def totals_of(data: Data) -> list[tuple[str, Any]]:
    """count and the sums of the summed columns"""
    totals: list[tuple[str, Any]] = [("count", len(data.rows))]
    for column in data.columns:
        if not column.sum:
            continue
        total = Decimal(0)
        for row in data.rows:
            n = number_of(row.get(column.key))
            if n is not None:
                total += n
        totals.append((column.key, int(total) if column.kind == INTEGER else total))
    return totals


def values_of(report: Report, origin) -> dict:
    """The parameters by the catalog: defaults, types, allowed values; a period of dateFrom and
    dateTo of at most 366 days (docs/04 §12.2)"""
    values: dict = {}
    for param in report.params:
        raw = (origin.param(param.name) or "").strip()
        if not raw and param.default is not None:
            raw = param.default
        if not raw:
            if param.required:
                raise problems.invalid(param.name, "Obrigatório.")
            continue
        invalid = problems.invalid(param.name, "Valor inválido.")
        match param.kind:
            case "date" | "month":
                text = raw + "-01" if param.kind == "month" else raw
                try:
                    values[param.name] = date.fromisoformat(text) if len(text) == 10 else None
                except ValueError:
                    raise invalid from None
                if values[param.name] is None:
                    raise invalid
            case "uuid":
                try:
                    if len(raw) != 36:
                        raise ValueError
                    values[param.name] = UUID(raw)
                except ValueError:
                    raise invalid from None
            case "boolean":
                if raw not in ("true", "false"):
                    raise invalid
                values[param.name] = raw == "true"
            case "decimal":
                try:
                    values[param.name] = Decimal(raw)
                except InvalidOperation:
                    raise invalid from None
                if not values[param.name].is_finite():
                    raise invalid
            case "enum":
                allowed = param.values() or []
                if raw not in allowed:
                    raise problems.invalid(param.name, "Use " + ", ".join(allowed) + ".")
                values[param.name] = raw
    start, end = values.get("dateFrom"), values.get("dateTo")
    if isinstance(start, date) and isinstance(end, date):
        if end < start:
            raise problems.invalid("dateTo", "A data final deve ser depois da inicial.")
        if (end - start).days >= MAX_PERIOD_DAYS:
            raise problems.invalid("dateTo", f"O período é de no máximo {MAX_PERIOD_DAYS} dias.")
    return values


def filters_of(c: Context) -> list[str]:
    """The period first, then what the report added"""
    filters = []
    start, end = c.date("dateFrom"), c.date("dateTo")
    if start is not None or end is not None:
        filters.append(f"Período: {day(start) if start else '…'} a {day(end) if end else '…'}")
    return filters + c.filters


def now() -> datetime:
    return datetime.now(UTC)
