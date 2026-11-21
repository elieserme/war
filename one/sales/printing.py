"""The data of a printed document (docs/04 §8): company, store, customer and the total in words"""

from decimal import ROUND_HALF_UP, Decimal

from accounts.models import Company
from registers.models import Partner, Store

UNITS = [
    "zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze",
    "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove",
]  # fmt: skip
TENS = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"]
HUNDREDS = [
    "", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos", "oitocentos",
    "novecentos",
]  # fmt: skip
SCALES = [("", ""), ("mil", "mil"), ("milhão", "milhões"), ("bilhão", "bilhões")]


def party(name, document=None, email=None, phone=None, address=None) -> dict:
    return {"name": name, "document": document, "email": email, "phone": phone, "address": address}


def address(street, number, district, city, state) -> str | None:
    parts = []
    if street:
        parts.append(f"{street}, {number}" if number else street)
    if district:
        parts.append(district)
    if city:
        parts.append(f"{city}/{state}" if state else city)
    return " — ".join(parts) or None


def company_party(company: str) -> dict | None:
    c = Company.objects.filter(id=company).first()
    if c is None:
        return None
    return party(c.legal_name, c.id, c.email, c.phone, address(c.street, c.number, c.district, c.city, c.state))


def store_party(tenant: str, store) -> dict | None:
    s = Store.objects.of(tenant).filter(id=store).first() if store else None
    return {**party(s.name, s.cnpj), "openingHours": s.opening_hours} if s else None


def contact(tenant: str, partner) -> tuple:
    """The partner's e-mail and phone, for the customer of the document"""
    p = Partner.objects.of(tenant).filter(id=partner).first() if partner else None
    return (p.email, p.phone) if p else (None, None)


def customer(name, document, email, phone) -> dict:
    return party(name or "Consumidor final", document or None, email, phone)


def in_words(amount: Decimal) -> str:
    """'cento e oitenta reais e trinta e cinco centavos'"""
    value = Decimal(amount).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
    reais = int(value)
    centavos = int((value - reais) * 100)
    words = ""
    if reais > 0 or centavos == 0:
        words = integer(reais)
        # "um milhão de reais", but "um milhão e cem reais"
        if reais == 1:
            words += " real"
        elif reais >= 1_000_000 and reais % 1_000_000 == 0:
            words += " de reais"
        else:
            words += " reais"
    if centavos > 0:
        if words:
            words += " e "
        words += integer(centavos) + (" centavo" if centavos == 1 else " centavos")
    return words


def integer(value: int) -> str:
    if value == 0:
        return UNITS[0]
    groups: list[str | None] = []
    numbers: list[int] = []
    scale = 0
    while value > 0:
        group = value % 1000
        numbers.insert(0, group)
        if group == 0:
            text = None
        elif scale == 1 and group == 1:
            text = "mil"
        else:
            name = ""
            if scale > 0:
                name = " " + SCALES[scale][0 if group == 1 else 1]
            text = hundreds_of(group) + name
        groups.insert(0, text)
        value //= 1000
        scale += 1
    words = ""
    for i, group in enumerate(groups):
        if group is None:
            continue
        if words:
            # "e" before the last group when it is below 100 or a round hundred
            last = all(later is None for later in groups[i + 1 :])
            number = numbers[i]
            words += " e " if last and (number < 100 or number % 100 == 0) else ", "
        words += group
    return words


def hundreds_of(value: int) -> str:
    if value == 100:
        return "cem"
    parts = []
    if value >= 100:
        parts.append(HUNDREDS[value // 100])
    rest = value % 100
    if rest >= 20 and rest % 10 == 0:
        parts.append(TENS[rest // 10])
    elif rest >= 20:
        parts.append(f"{TENS[rest // 10]} e {UNITS[rest % 10]}")
    elif rest > 0:
        parts.append(UNITS[rest])
    return " e ".join(parts)
