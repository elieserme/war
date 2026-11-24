"""
The description of a resource (docs/02 §7.1, §8.1), as the Spec of the Go API: its fields (JSON
name, model attribute, kind, rules, transform, default, mode) and its children. The generic CRUD
(core.resources) reads bodies, checks them, filters, sorts and answers from it, so every entity
keeps the same messages and statuses.

A value of a field is one of: None, str, UUID, bool, int, Decimal, date, datetime (an instant),
list[str], list[UUID], or a JSON value.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field, replace
from datetime import UTC, date, datetime
from decimal import Decimal, InvalidOperation
from enum import Enum, auto
from typing import Any
from uuid import UUID

from djmoney.money import Money

from core import problems
from core.ids import parse_uuid
from core.json import instant, scaled
from core.text import is_email, normalize_cnpj, only_digits, sao_paulo_today, utf16_len


class Kind(Enum):
    TEXT = auto()
    UUID = auto()
    BOOL = auto()
    SMALLINT = auto()
    INT = auto()
    BIGINT = auto()
    DECIMAL = auto()
    DATE = auto()
    INSTANT = auto()
    TEXT_LIST = auto()
    UUID_LIST = auto()
    JSON = auto()

    @property
    def described(self) -> str:
        return {
            Kind.TEXT: "um texto",
            Kind.UUID: "um UUID",
            Kind.BOOL: "true ou false",
            Kind.SMALLINT: "um número inteiro",
            Kind.INT: "um número inteiro",
            Kind.BIGINT: "um número inteiro",
            Kind.DECIMAL: "um número",
            Kind.DATE: "uma data (aaaa-mm-dd)",
            Kind.INSTANT: "um instante (ISO 8601)",
            Kind.TEXT_LIST: "uma lista de textos",
            Kind.UUID_LIST: "uma lista de UUIDs",
        }.get(self, "um valor JSON")

    @property
    def is_list(self) -> bool:
        return self in (Kind.TEXT_LIST, Kind.UUID_LIST, Kind.JSON)

    @property
    def is_integer(self) -> bool:
        return self in (Kind.SMALLINT, Kind.INT, Kind.BIGINT)


class Transform(Enum):
    NONE = auto()
    UPPER = auto()  # names: kept and answered in upper case
    TRIM_UPPER = auto()  # codes: trimmed, upper case
    EMAIL = auto()  # optional e-mails: trimmed, lower case, blank as null
    CNPJ = auto()  # CNPJ without punctuation, blank as null
    DIGITS = auto()  # documents and CEP: digits (and the letters of the CNPJ), blank as null
    BLANK_NULL = auto()  # optional texts: trimmed, blank as null
    UPPER_OR_NULL = auto()  # codes that may be absent: trimmed, upper case, blank as null


class Mode(Enum):
    READ_WRITE = auto()  # taken from the body and answered
    READ_ONLY = auto()  # answered, ignored in the body (kept by the API: isSystem, averageCost)
    HIDDEN = auto()  # stored and audited, never in the API (the key of an image)
    DERIVED = auto()  # answered, ignored in the body and not in the history (a balance)


@dataclass(frozen=True)
class Rule:
    tag: str = ""
    param: str = ""
    pattern: str = ""
    message: str = ""
    element_not_blank: bool = False
    element_max: int = 0


NOT_NULL = Rule("notnull")
NOT_BLANK = Rule("notblank")
NOT_EMPTY = Rule("notempty")
EMAIL = Rule("emailx")
PAST = Rule("past")
ASSERT_TRUE = Rule("istrue")


def max_len(n: int) -> Rule:
    return Rule("size", f"0_{n}")


def size(lo: int, hi: int) -> Rule:
    return Rule("size", f"{lo}_{hi}")


def minimum(n: int) -> Rule:
    return Rule("minimum", str(n))


def maximum(n: int) -> Rule:
    return Rule("maximum", str(n))


def digits(i: int, f: int) -> Rule:
    return Rule("digits", f"{i}_{f}")


def pattern(p: str, message: str = "") -> Rule:
    return Rule(pattern=p, message=message)


def elements(not_blank: bool, max_length: int) -> Rule:
    return Rule("elements", element_not_blank=not_blank, element_max=max_length)


def decimal_min(limit: str, inclusive: bool = True) -> Rule:
    return Rule("decmin", f"{limit}_{str(inclusive).lower()}")


def decimal_max(limit: str, inclusive: bool = True) -> Rule:
    return Rule("decmax", f"{limit}_{str(inclusive).lower()}")


def message(rule: Rule) -> str:
    tag, param = rule.tag, rule.param
    if tag == "notnull":
        return "não deve ser nulo"
    if tag == "notblank":
        return "não deve estar em branco"
    if tag == "notempty":
        return "não deve estar vazio"
    if tag == "size":
        lo, hi = param.split("_")
        return f"tamanho deve ser entre {lo} e {hi}"
    if tag == "minimum":
        return "deve ser maior que ou igual à " + param
    if tag == "maximum":
        return "deve ser menor que ou igual à " + param
    if tag in ("decmin", "decmax"):
        limit, inclusive = param.split("_")
        if tag == "decmin":
            return ("deve ser maior que ou igual à " if inclusive == "true" else "deve ser maior que ") + limit
        return ("deve ser menor que ou igual à " if inclusive == "true" else "deve ser menor que ") + limit
    if tag == "digits":
        i, f = param.split("_")
        return f"valor numérico fora do limite (<{i} dígitos>.<{f} dígitos> esperados)"
    if tag == "emailx":
        return "deve ser um endereço de e-mail bem formado"
    if tag == "past":
        return "deve ser uma data passada"
    if tag == "istrue":
        return "deve ser verdadeiro"
    return "inválido"


def _number(value) -> Decimal | None:
    if isinstance(value, bool):
        return None
    if isinstance(value, int | Decimal):
        return Decimal(value)
    return None


def passes(rule: Rule, value) -> bool:
    tag = rule.tag
    if tag == "notnull":
        return value is not None
    if tag == "notblank":
        return isinstance(value, str) and value.strip() != ""
    if tag == "notempty":
        return value is not None and len(value) > 0
    if value is None:
        return True
    if tag == "size":
        lo, hi = (int(x) for x in rule.param.split("_"))
        n = utf16_len(value) if isinstance(value, str) else len(value)
        return lo <= n <= hi
    if tag in ("minimum", "maximum"):
        n = _number(value)
        if n is None:
            return True
        return n >= Decimal(rule.param) if tag == "minimum" else n <= Decimal(rule.param)
    if tag in ("decmin", "decmax"):
        n = _number(value)
        if n is None:
            return True
        limit, inclusive = rule.param.split("_")
        limit = Decimal(limit)
        if tag == "decmin":
            return n >= limit if inclusive == "true" else n > limit
        return n <= limit if inclusive == "true" else n < limit
    if tag == "digits":
        n = _number(value)
        if n is None:
            return True
        i, f = (int(x) for x in rule.param.split("_"))
        # Bean Validation's @Digits: integer digits = precision - scale, fraction digits = scale,
        # of the value as written ("1.50" has 2)
        _, digits_, exponent = n.as_tuple()
        fraction = max(-exponent, 0)
        integer = max(len(digits_) - fraction, 0) if exponent < 0 else len(digits_) + exponent
        return integer <= i and fraction <= f
    if tag == "emailx":
        return not isinstance(value, str) or value == "" or is_email(value)
    if tag == "past":
        return not isinstance(value, date) or value < sao_paulo_today()
    if tag == "istrue":
        return value is True
    return True


class Errors:
    """The messages of a body by the path of their field (user.email, items[0].quantity)"""

    def __init__(self):
        self.fields: dict[str, list[str]] = {}

    def add(self, path: str, msg: str):
        self.fields.setdefault(path, []).append(msg)

    def check(self):
        if self.fields:
            raise problems.validation(self.fields)

    def __bool__(self):
        return bool(self.fields)


def check(errs: Errors, path: str, value, rules) -> None:
    for rule in rules:
        if rule.tag == "elements":
            for i, text in enumerate(value or []):
                at = f"{path}[{i}].<list element>"
                if rule.element_not_blank and text.strip() == "":
                    errs.add(at, "não deve estar em branco")
                if utf16_len(text) > rule.element_max:
                    errs.add(at, f"tamanho deve ser entre 0 e {rule.element_max}")
        elif rule.pattern:
            if isinstance(value, str) and not re.fullmatch(rule.pattern, value):
                errs.add(path, rule.message or f'deve corresponder a "{rule.pattern}"')
        elif not passes(rule, value):
            errs.add(path, message(rule))


def bad_json(path: str, kind: Kind) -> problems.Problem:
    return problems.bad_request(f"JSON inválido: o valor de '{path}' deve ser {kind.described}.")


def parse_date(text: str) -> date | None:
    if not isinstance(text, str) or not re.fullmatch(r"\d{4}-\d{2}-\d{2}", text):
        return None
    try:
        return date.fromisoformat(text)
    except ValueError:
        return None


def parse_instant(text: str) -> datetime | None:
    """An instant with an offset (…Z, …-03:00), or without one as UTC"""
    if not isinstance(text, str):
        return None
    try:
        value = datetime.fromisoformat(text)
    except ValueError:
        return None
    if value.tzinfo is None:
        value = value.replace(tzinfo=UTC)
    return value.astimezone(UTC)


def read_kind(kind: Kind, value) -> tuple[Any, bool]:
    """A JSON value of a kind; False when it is not of it"""
    match kind:
        case Kind.TEXT:
            return value, isinstance(value, str)
        case Kind.UUID:
            parsed = parse_uuid(value) if isinstance(value, str) else None
            return parsed, parsed is not None
        case Kind.BOOL:
            return value, isinstance(value, bool)
        case Kind.SMALLINT | Kind.INT | Kind.BIGINT:
            if isinstance(value, bool):
                return None, False
            if isinstance(value, int):
                return value, True
            if isinstance(value, Decimal) and value == value.to_integral_value():
                return int(value), True
            return None, False
        case Kind.DECIMAL:
            if isinstance(value, bool):
                return None, False
            if isinstance(value, int | Decimal):
                return Decimal(value), True
            if isinstance(value, str):
                try:
                    parsed = Decimal(value.strip())
                except InvalidOperation:
                    return None, False
                return parsed, parsed.is_finite()
            return None, False
        case Kind.DATE:
            parsed = parse_date(value)
            return parsed, parsed is not None
        case Kind.INSTANT:
            parsed = parse_instant(value)
            return parsed, parsed is not None
        case Kind.TEXT_LIST:
            ok = isinstance(value, list) and all(isinstance(v, str) for v in value)
            return value, ok
        case Kind.UUID_LIST:
            if not isinstance(value, list):
                return None, False
            ids = [parse_uuid(v) if isinstance(v, str) else None for v in value]
            return ids, all(i is not None for i in ids)
        case _:
            return value, True


def to_json(kind: Kind, value, scale: int = 2):
    """A value as the API answers it"""
    if value is None:
        return None
    match kind:
        case Kind.DECIMAL:
            return scaled(value, scale)
        case Kind.DATE:
            return value.isoformat()
        case Kind.INSTANT:
            return instant(value)
        case Kind.UUID:
            return str(value)
        case Kind.UUID_LIST:
            return [str(v) for v in value]
        case _:
            return value


def _blank_null(text: str):
    return text or None


@dataclass(frozen=True)
class Field:
    name: str
    kind: Kind = Kind.TEXT
    attr: str = ""  # the model attribute; snake_case of the name when empty
    scale: int = 2
    required_value: bool = False  # a value type: null is refused (400)
    rules: tuple = ()
    transform: Transform = Transform.NONE
    default: Any = None
    default_today: bool = False
    default_empty: bool = False
    mode: Mode = Mode.READ_WRITE
    one_of: tuple = ()
    virtual: bool = False  # not a column: the hooks load and store it (load, store)

    @property
    def model_attr(self) -> str:
        return self.attr or re.sub(r"(?<!^)(?=[A-Z])", "_", self.name).lower()

    def with_(self, *rules: Rule) -> Field:
        return replace(self, rules=tuple(rules))

    def as_(self, transform: Transform) -> Field:
        return replace(self, transform=transform)

    def in_(self, mode: Mode) -> Field:
        return replace(self, mode=mode)

    def value(self, default) -> Field:
        """A value type with its default: absent takes it, null is refused"""
        return replace(self, default=default, required_value=True)

    def or_(self, default) -> Field:
        return replace(self, default=default)

    def today(self) -> Field:
        return replace(self, default_today=True, required_value=True)

    def or_empty(self) -> Field:
        return replace(self, default_empty=True)

    def of(self, *values: str) -> Field:
        return replace(self, one_of=tuple(values))

    def kept_by_hooks(self) -> Field:
        return replace(self, virtual=True)

    @property
    def answered(self) -> bool:
        return self.mode != Mode.HIDDEN

    @property
    def audited(self) -> bool:
        return self.mode != Mode.DERIVED

    @property
    def from_body(self) -> bool:
        return self.mode == Mode.READ_WRITE

    def default_value(self):
        if self.default_today:
            return sao_paulo_today()
        if self.default_empty:
            return []
        if self.kind == Kind.DECIMAL and isinstance(self.default, str):
            return Decimal(self.default)
        return self.default

    def read(self, value, present: bool, path: str):
        """The value of a JSON body: 400 when it is not of the kind"""
        if not present:
            return self.default_value()
        if value is None:
            if self.required_value:
                raise bad_json(path, self.kind)
            if self.default_empty:
                return []
            return None
        parsed, ok = read_kind(self.kind, value)
        if not ok:
            raise bad_json(path, self.kind)
        return parsed

    def apply(self, value):
        """What the setter of the model did to a text, before the checks"""
        if not isinstance(value, str):
            return value
        match self.transform:
            case Transform.UPPER:
                return value.upper()
            case Transform.TRIM_UPPER:
                return value.strip().upper()
            case Transform.EMAIL:
                return _blank_null(value.strip().lower())
            case Transform.CNPJ:
                return normalize_cnpj(value) if value.strip() else None
            case Transform.DIGITS:
                return only_digits(value)
            case Transform.BLANK_NULL:
                return _blank_null(value.strip())
            case Transform.UPPER_OR_NULL:
                return _blank_null(value.strip().upper())
        return value

    def json(self, value):
        return to_json(self.kind, value, self.scale)

    def from_model(self, instance):
        value = getattr(instance, self.model_attr)
        if isinstance(value, Money):
            value = value.amount
        if self.kind == Kind.INSTANT and isinstance(value, datetime):
            return value.astimezone(UTC)
        return value


# Constructors in the style of the Go specs


def F(name: str, kind: Kind = Kind.TEXT, attr: str = "") -> Field:  # noqa: N802
    return Field(name=name, kind=kind, attr=attr)


def Dec(name: str, scale: int, attr: str = "") -> Field:  # noqa: N802
    return Field(name=name, kind=Kind.DECIMAL, scale=scale, attr=attr)


@dataclass
class Child:
    """A collection kept with its record (the models of a brand, the items of an order)"""

    name: str
    model: Any
    parent_attr: str  # the FK attribute of the child to its record ("brand")
    fields: list[Field]
    order: tuple = ("id",)
    rules: tuple = ()  # of the list itself (at most 50 addresses)

    def row(self) -> dict:
        return {"id": None, **{f.name: f.default_value() for f in self.fields}}


@dataclass
class Spec:
    entity: str  # the type in the history and the tag of the OpenAPI document
    model: Any
    permission: str  # colors → colors.read, colors.create, ...
    fields: list[Field]
    children: list[Child] = field(default_factory=list)
    hooks: Any = None
    search: list[str] = field(default_factory=list)  # the fields of ?q=
    extra: list[str] = field(default_factory=list)  # query parameters a Filter hook reads
    trash_permission: str = ""  # roles: roles.delete
    guard: str = ""  # one permission for every action (stock.transfer)
    inputs: list[Field] = field(default_factory=list)  # body fields the hooks read (the document only)
    # A POST with the id of a record the company already has answers 200 with it rather than 409:
    # a client that creates offline (the desktop, 12 §3.4) sends again safely
    client_ids: bool = False

    def __post_init__(self):
        from core.hooks import NoHooks

        if self.hooks is None:
            self.hooks = NoHooks()

    def action(self, name: str) -> str:
        return self.guard or f"{self.permission}.{name}"

    @property
    def trash(self) -> str:
        return self.guard or self.trash_permission or f"{self.permission}.trash"

    def empty(self) -> Record:
        """A record with the defaults of its fields"""
        return Record(self, None, {f.name: f.default_value() for f in self.fields}, {c.name: [] for c in self.children})

    def field(self, name: str) -> Field | None:
        return next((f for f in self.fields if f.name == name), None)


class Record:
    """A record of a Spec as the API sees it: its id, the values of its fields by name, its
    children (rows with an id and their values) and the body it was read from"""

    def __init__(self, spec: Spec, id: UUID | None = None, values=None, children=None, body=None):
        self.spec = spec
        self.id = id
        self.values: dict[str, Any] = values if values is not None else {}
        self.children: dict[str, list[dict]] = children if children is not None else {}
        self.body: dict = body or {}
        self.instance = None  # the model row, once read or written

    def get(self, name: str):
        return self.values.get(name)

    def set(self, name: str, value):
        self.values[name] = value

    def clone(self) -> Record:
        return Record(
            self.spec,
            self.id,
            dict(self.values),
            {k: [dict(r) for r in v] for k, v in self.children.items()},
            self.body,
        )

    def view(self, include=lambda f: f.answered) -> dict:
        """The record as JSON (answered fields), its children after its fields"""
        out = {"id": str(self.id) if self.id else None}
        for f in self.spec.fields:
            if include(f):
                out[f.name] = f.json(self.values.get(f.name))
        for child in self.spec.children:
            rows = []
            for row in self.children.get(child.name, []):
                item = {"id": str(row["id"]) if row.get("id") else None}
                for f in child.fields:
                    if include(f):
                        item[f.name] = f.json(row.get(f.name))
                rows.append(item)
            out[child.name] = rows
        return out

    def snapshot(self) -> dict:
        """What the history keeps: every field but the derived ones (hidden included)"""
        return self.view(include=lambda f: f.audited)


def read_record(spec: Spec, body) -> Record:
    """A body as a record: 400 when a value is not of its kind; the rules are checked by
    check_record"""
    if body is None:
        raise problems.invalid("entity", "não deve ser nulo")
    if not isinstance(body, dict):
        raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
    entity = body
    from core.ids import body_id

    record = Record(spec, body_id(entity.get("id")), body=entity)
    for f in spec.fields:
        if not f.from_body:
            record.values[f.name] = f.default_value()
            continue
        value = f.read(entity.get(f.name), f.name in entity, f.name)
        record.values[f.name] = f.apply(value)
    for child in spec.children:
        record.children[child.name] = read_rows(child, entity.get(child.name))
    return record


def read_rows(child: Child, raw) -> list[dict]:
    """The rows of a child in a body (None: none); 400 when a value is not of its kind"""
    from core.ids import body_id

    if raw is None:
        return []
    if not isinstance(raw, list):
        raise bad_json(child.name, Kind.JSON)
    rows = []
    for i, item in enumerate(raw):
        if not isinstance(item, dict):
            raise problems.bad_request(f"JSON inválido: o valor de '{child.name}[{i}]' deve ser um objeto.")
        row = {"id": body_id(item.get("id"))}
        for f in child.fields:
            if not f.from_body:
                row[f.name] = f.default_value()
                continue
            path = f"{child.name}[{i}].{f.name}"
            row[f.name] = f.apply(f.read(item.get(f.name), f.name in item, path))
        rows.append(row)
    return rows


def check_rows(child: Child, rows: list[dict], errs: Errors) -> None:
    check(errs, child.name, rows, child.rules)
    for i, row in enumerate(rows):
        for f in child.fields:
            if f.from_body:
                check(errs, f"{child.name}[{i}].{f.name}", row.get(f.name), f.rules)


def record_from_snapshot(spec: Spec, data: dict) -> Record:
    """A record of the history: its audited values (to answer it or to add it again)"""
    from core.ids import parse_uuid

    data = data if isinstance(data, dict) else {}
    record = Record(spec, parse_uuid(data.get("id")))
    for f in spec.fields:
        record.values[f.name] = f.default_value() if not f.audited else None
        if f.audited and data.get(f.name) is not None:
            value, ok = read_kind(f.kind, data[f.name])
            record.values[f.name] = value if ok else None
    for child in spec.children:
        rows = []
        for item in data.get(child.name) or []:
            item = item if isinstance(item, dict) else {}
            row = {"id": parse_uuid(item.get("id"))}
            for f in child.fields:
                row[f.name] = None
                if item.get(f.name) is not None:
                    value, ok = read_kind(f.kind, item[f.name])
                    row[f.name] = value if ok else None
            rows.append(row)
        record.children[child.name] = rows
    return record


def check_record(record: Record, errs: Errors) -> None:
    for f in record.spec.fields:
        if f.from_body:
            check(errs, f.name, record.values.get(f.name), f.rules)
    for child in record.spec.children:
        check(errs, child.name, record.children.get(child.name, []), child.rules)
        for i, row in enumerate(record.children.get(child.name, [])):
            for f in child.fields:
                if f.from_body:
                    check(errs, f"{child.name}[{i}].{f.name}", row.get(f.name), f.rules)


def typed(item: dict, name: str, kind: Kind, path: str = ""):
    """A value of a hand-written body: None when absent or null, 400 when not of the kind"""
    value = item.get(name)
    if value is None:
        return None
    parsed, valid = read_kind(kind, value)
    if not valid:
        raise bad_json(path or name, kind)
    return parsed


def items_of(body: dict, name: str = "items") -> list | None:
    """A list of objects (or nulls) of a hand-written body; None when absent"""
    value = body.get(name)
    if value is None:
        return None
    if not isinstance(value, list):
        raise bad_json(name, Kind.JSON)
    for i, item in enumerate(value):
        if item is not None and not isinstance(item, dict):
            raise problems.bad_request(f"JSON inválido: o valor de '{name}[{i}]' deve ser um objeto.")
    return value
