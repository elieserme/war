"""Record ids: UUID v7, made by the API when the body brings none (docs/02 §7.1)"""

import re
import uuid

from core import problems

_UUID = re.compile(r"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")


def new_id() -> uuid.UUID:
    return uuid.uuid7()


def parse_uuid(text) -> uuid.UUID | None:
    """A UUID in its standard form of 36 characters"""
    if isinstance(text, uuid.UUID):
        return text
    if not isinstance(text, str) or not _UUID.fullmatch(text):
        return None
    return uuid.UUID(text)


def is_v7(id_: uuid.UUID) -> bool:
    return id_.version == 7 and id_.variant == uuid.RFC_4122


def not_v7_message(id_: uuid.UUID) -> str:
    return f"Invalid UUID version: expected version 7, got version {str(id_)[14]}"


def path_id(text: str) -> uuid.UUID:
    """An id of the path; 400 when it is not a UUID"""
    try:
        return uuid.UUID(text)
    except ValueError, TypeError:
        raise problems.bad_request("Parâmetro inválido no caminho.") from None


def body_id(value) -> uuid.UUID | None:
    """The id a body brings: none, or a UUID (400 otherwise); the v7 check is the resource's"""
    if value is None:
        return None
    parsed = parse_uuid(value)
    if parsed is None:
        raise problems.bad_request("JSON inválido: o valor de 'id' deve ser um UUID.")
    return parsed


def check_v7(id_: uuid.UUID | None, prefix: str = "JSON inválido: ") -> None:
    if id_ is not None and not is_v7(id_):
        raise problems.bad_request(prefix + not_v7_message(id_))
