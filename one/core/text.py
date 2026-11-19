"""Texts and Brazilian documents, as the Go API checks them (core/documents.go, validation.go)"""

import re
from datetime import UTC, date, datetime, timedelta, timezone

# The company's day: São Paulo without daylight saving (UTC-3)
SAO_PAULO = timezone(timedelta(hours=-3), "BRT")

STATES = [
    "AC",
    "AL",
    "AP",
    "AM",
    "BA",
    "CE",
    "DF",
    "ES",
    "GO",
    "MA",
    "MT",
    "MS",
    "MG",
    "PA",
    "PB",
    "PR",
    "PE",
    "PI",
    "RJ",
    "RN",
    "RS",
    "RO",
    "RR",
    "SC",
    "SP",
    "SE",
    "TO",
]

_EMAIL_LOCAL = re.compile(r"[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+(\.[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+)*")
_EMAIL_DOMAIN = re.compile(r"([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*")


def sao_paulo_today() -> date:
    return datetime.now(SAO_PAULO).date()


def start_of_day(day: date) -> datetime:
    """The start of a day of the company (São Paulo), as an instant"""
    return datetime(day.year, day.month, day.day, 3, tzinfo=UTC)


def utf16_len(text: str) -> int:
    """The length Java counts (UTF-16 code units), which the size rules use"""
    return len(text.encode("utf-16-le")) // 2


def is_email(text: str) -> bool:
    at = text.rfind("@")
    if at <= 0 or at >= len(text) - 1:
        return False
    return bool(_EMAIL_LOCAL.fullmatch(text[:at]) and _EMAIL_DOMAIN.fullmatch(text[at + 1 :]))


def normalize_cnpj(text: str) -> str:
    """Digits and upper-case letters (the alphanumeric CNPJ), the rest dropped"""
    out = []
    for c in text:
        if "0" <= c <= "9" or "A" <= c <= "Z":
            out.append(c)
        elif "a" <= c <= "z":
            out.append(c.upper())
    return "".join(out)


def only_digits(text: str) -> str | None:
    """123.456.789-09 → 12345678909 (letters kept for the CNPJ); blank → None"""
    if not text.strip():
        return None
    return normalize_cnpj(text)


def strict_digits(text: str) -> str | None:
    """Only the digits; blank → None"""
    if not text.strip():
        return None
    return "".join(c for c in text if "0" <= c <= "9")


def _all_same(text: str) -> bool:
    return all(c == text[0] for c in text)


def _cnpj_digit(cnpj: str, length: int) -> int:
    total, weight = 0, length - 7
    for i in range(length):
        total += (ord(cnpj[i]) - ord("0")) * weight
        weight = 9 if weight == 2 else weight - 1
    rest = total % 11
    return 11 - rest if rest >= 2 else 0


def is_valid_cnpj(cnpj: str) -> bool:
    if len(cnpj) != 14 or _all_same(cnpj):
        return False
    for i, c in enumerate(cnpj):
        digit = "0" <= c <= "9"
        if (i < 12 and not digit and not ("A" <= c <= "Z")) or (i >= 12 and not digit):
            return False
    return _cnpj_digit(cnpj, 12) == int(cnpj[12]) and _cnpj_digit(cnpj, 13) == int(cnpj[13])


def is_valid_cpf(cpf: str) -> bool:
    if len(cpf) != 11 or _all_same(cpf) or not cpf.isdigit():
        return False

    def digit(length: int) -> int:
        total = sum(int(cpf[i]) * (length + 1 - i) for i in range(length))
        rest = total * 10 % 11
        return 0 if rest == 10 else rest

    return digit(9) == int(cpf[9]) and digit(10) == int(cpf[10])


def is_valid_gtin(gtin: str) -> bool:
    n = len(gtin)
    if (n != 8 and not 12 <= n <= 14) or not gtin.isdigit():
        return False
    total, weight = 0, 3
    for i in range(n - 2, -1, -1):
        total += int(gtin[i]) * weight
        weight = 4 - weight
    return (10 - total % 10) % 10 == int(gtin[-1])


def is_valid_state(state: str) -> bool:
    return state in STATES


def is_valid_zip(zip_code: str) -> bool:
    return len(zip_code) == 8 and zip_code.isdigit()
