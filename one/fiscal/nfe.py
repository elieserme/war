"""
The NF-e of a sale (docs/11 §5), the contract of the Go API (api/internal/fiscal/nfe.go), for the
Simples Nacional and the MEI (CSOSN): the products of the sale with their discounts, the freight and
the other expenses apportioned, the customer as the destinatário (required), the payments of the
sale. The series and the number are reserved in fiscal_settings in the transaction of the document;
the number of a rejected NF-e (or of one the ACBr API refused) is used again, as the SEFAZ did not
use it.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime
from decimal import ROUND_HALF_UP, Decimal

from django.conf import settings as django_settings
from django.db import IntegrityError, transaction
from django.db.models import Q
from django.urls import path

from core import access, problems
from core.audit import now
from core.documents import invalid_status
from core.http import json_response
from core.ids import new_id
from core.resources import View
from core.text import utf16_len
from fiscal import acbr
from fiscal.documents import (
    AUTHORIZED,
    CANCELLED,
    DENIED,
    FAILED,
    PENDING,
    REJECTED,
    amount_of,
    check,
    money,
    not_ready,
    parse_instant,
    view,
)
from fiscal.limit import check_plan
from fiscal.models import FiscalDocument, FiscalEvent, FiscalSettings
from fiscal.views import BRT, DIGITS, NOT_CNPJ, available, company_of, crt, load, missing, synced

CENT = Decimal("0.01")

SIMPLES_TEXT = (
    "DOCUMENTO EMITIDO POR ME OU EPP OPTANTE PELO SIMPLES NACIONAL. NÃO GERA DIREITO A CRÉDITO FISCAL DE IPI."
)
# The name of the destinatário that the SEFAZ requires in homologação
HOMOLOGATION_NAME = "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"

# The codes of missing (GET /fiscal/settings) that stop an NF-e
NFE_MISSING = {
    "email": "o e-mail da empresa",
    "address": "o endereço completo da empresa",
    "stateRegistration": "a inscrição estadual",
    "taxRegime": "o regime Simples Nacional ou MEI",
    "certificate": "o certificado digital",
    "certificateExpired": "um certificado digital dentro da validade",
}

# The code of the SEFAZ for a kind of payment method
T_PAG = {
    "cash": "01",
    "credit_card": "03",
    "debit_card": "04",
    "store_credit": "05",
    "bank_slip": "15",
    "pix": "17",
    "bank_transfer": "18",
    "voucher": "99",
    "other": "99",
}

# The code of a card brand, when the sale named it
T_BAND = {
    "visa": "01",
    "mastercard": "02",
    "master": "02",
    "amex": "03",
    "american express": "03",
    "sorocred": "04",
    "diners": "05",
    "elo": "06",
    "hipercard": "07",
    "aura": "08",
    "cabal": "09",
}


@dataclass
class Line:
    """A product of the sale as the NF-e needs it"""

    sku: str
    description: str
    unit: str | None
    barcode: str | None
    ncm: str | None
    cest: str | None
    cfop: str | None
    csosn: str | None
    origin: int
    quantity: Decimal
    unit_price: Decimal
    gross: Decimal
    discount: Decimal
    freight: Decimal = Decimal(0)
    other: Decimal = Decimal(0)


def unprocessable(code: str, title: str, detail: str) -> problems.Problem:
    return problems.Problem(422, code, title, detail)


def limit(text: str, size: int) -> str:
    return text if len(text) <= size else text[:size]


def gtin(barcode: str | None) -> str:
    """The barcode when it is a GTIN (8, 12, 13 or 14 digits), else SEM GTIN"""
    b = DIGITS.sub("", barcode or "")
    return b if len(b) in (8, 12, 13, 14) else "SEM GTIN"


def cfop(line: Line, s: FiscalSettings, interstate: bool) -> str:
    """The one of the product, or the default of the settings; the first digit follows the
    destination (5 within the state, 6 to another)"""
    c = DIGITS.sub("", line.cfop or "")
    if len(c) != 4:
        return s.nfe_cfop_interstate if interstate else s.nfe_cfop_internal
    if interstate and c[0] == "5":
        return "6" + c[1:]
    if not interstate and c[0] == "6":
        return "5" + c[1:]
    return c


def icms(line: Line) -> dict | None:
    """The group of the CSOSN of the product (102 when empty); 101 and 201 need the credit rate of
    the Simples, which the settings do not have yet"""
    csosn = (line.csosn or "").strip()
    if csosn in ("", "102", "103", "300", "400"):
        return {"ICMSSN102": {"orig": line.origin, "CSOSN": csosn or "102"}}
    if csosn == "500":
        return {"ICMSSN500": {"orig": line.origin, "CSOSN": csosn}}
    if csosn == "900":
        return {"ICMSSN900": {"orig": line.origin, "CSOSN": csosn}}
    return None


def apportion(amount: Decimal, lines: list[Line], field: str) -> None:
    """Splits amount between the lines by their totals; the last takes the cents"""
    total = sum((x.gross - x.discount for x in lines), Decimal(0))
    given = Decimal(0)
    for i, x in enumerate(lines):
        if i == len(lines) - 1:
            share = amount - given
        elif total > 0:
            share = (amount * (x.gross - x.discount) / total).quantize(CENT, ROUND_HALF_UP)
        else:
            share = Decimal(0)
        given += share
        setattr(x, field, share)


@dataclass
class Source:
    """What the NF-e takes of a sale, or of a delivered service order (docs/11 §11.1)"""

    kind: str
    code: str
    label: str
    channel: str
    notes: str | None
    customer: object
    lines: list[Line]
    paid: list
    payment_term_id: object
    freight: Decimal
    other: Decimal


def sale_source(sale) -> Source:
    return Source(
        "sales_order",
        sale.code,
        "Venda " + sale.code,
        sale.channel,
        sale.notes,
        sale.customer,
        lines_of(sale),
        list(sale.payments.select_related("payment_method").order_by("created_at", "id")),
        sale.payment_term_id,
        amount_of(sale.freight_amount),
        amount_of(sale.other_amount),
    )


def order_source(order) -> Source:
    """A service order as its NF-e needs it: the parts with their discounts, the share of the parts
    in the discount and the other expenses of the order (the rest goes with the services, as the
    NFS-e takes it), the payments of the delivery"""
    products, services = amount_of(order.subtotal_products), amount_of(order.subtotal_services)
    whole = products + services

    def parts_share(value: Decimal) -> Decimal:
        if value <= 0 or whole <= 0:
            return Decimal(0)
        return value - (value * services / whole).quantize(CENT, ROUND_HALF_UP)

    lines = []
    for item in order.items.select_related("product", "product__unit").order_by("line"):
        p = item.product
        if item.kind != "product":
            continue
        gross = (item.quantity * amount_of(item.unit_price)).quantize(CENT, ROUND_HALF_UP)
        lines.append(
            Line(
                sku=p.sku,
                description=item.description,
                unit=p.unit.code if p.unit_id else None,
                barcode=p.barcode,
                ncm=p.ncm,
                cest=p.cest,
                cfop=p.cfop_default,
                csosn=p.cst_csosn,
                origin=p.origin,
                quantity=item.quantity,
                unit_price=amount_of(item.unit_price),
                gross=gross,
                discount=amount_of(item.discount_amount),
            )
        )
    if lines:
        extra = parts_share(amount_of(order.discount_amount))
        before = [x.discount for x in lines]
        apportion(extra, lines, "discount")
        for x, given in zip(lines, before, strict=True):
            x.discount += given
    return Source(
        "service_order",
        order.code,
        "OS " + order.code,
        "" if order.service_location == "in_store" else "field",
        order.customer_notes,
        order.customer,
        lines,
        list(order.payments.select_related("payment_method").order_by("created_at", "id")),
        order.payment_term_id,
        Decimal(0),
        parts_share(amount_of(order.other_amount)),
    )


def payments(src: Source, total: Decimal) -> tuple[list[dict], Decimal]:
    """The detPag of the sale: its payments as they are when they add up to the nota (the cash
    given and the change), else in proportion to it (a sale with services)"""
    paid = src.paid
    if not paid:
        if src.payment_term_id:
            return [{"indPag": 1, "tPag": "05", "vPag": money(total)}], Decimal(0)
        return [{"indPag": 0, "tPag": "99", "xPag": "Outros", "vPag": money(total)}], Decimal(0)
    amounts = [amount_of(p.amount) for p in paid]
    whole = sum(amounts, Decimal(0))
    exact = whole == total
    out, change, given = [], Decimal(0), Decimal(0)
    for i, (p, amount) in enumerate(zip(paid, amounts, strict=True)):
        value = amount
        if not exact:
            if i == len(paid) - 1:
                value = total - given
            elif whole > 0:
                value = (amount * total / whole).quantize(CENT, ROUND_HALF_UP)
        given += value
        received = amount_of(p.received_amount) if p.received_amount is not None else None
        if exact and received is not None and received > amount:
            change += received - amount
            value = received
        kind = p.payment_method.kind
        code = T_PAG.get(kind, "99")
        pay: dict = {"indPag": 0, "tPag": code, "vPag": money(value)}
        if p.installments > 1 or kind in ("bank_slip", "store_credit"):
            pay["indPag"] = 1
        if code == "99":
            # The SEFAZ asks the name of an other method
            name = p.payment_method.name.strip()
            pay["xPag"] = limit(name if utf16_len(name) >= 2 else "Outros", 60)
        if code in ("03", "04", "17"):
            card: dict = {"tpIntegra": 2}
            brand = T_BAND.get((p.card_brand or "").strip().lower())
            if brand:
                card["tBand"] = brand
            if (p.authorization_code or "").strip():
                card["cAut"] = limit(p.authorization_code.strip(), 128)
            pay["card"] = card
        out.append(pay)
    return out, change


def ind_pres(channel: str) -> int:
    """The presence of the buyer by the channel of the sale"""
    return {"online": 2, "phone": 3, "field": 9}.get(channel, 1)


def default_address(customer):
    from registers.models import PartnerAddress

    addresses = PartnerAddress.objects.of(customer.tenant_id).filter(partner_id=customer.id, country="BR")
    chosen = sorted(
        addresses.order_by("created_at", "id"), key=lambda a: (not a.is_default, a.kind != "billing", a.kind != "main")
    )
    return chosen[0] if chosen else None


def dest(customer, environment: str) -> tuple[dict, bool]:
    """The customer of the sale: required, with its CPF or CNPJ and its full address"""
    if customer is None:
        raise unprocessable(
            "fiscal_customer_required",
            "Venda sem cliente",
            "A NF-e precisa de um cliente cadastrado, com CPF ou CNPJ e endereço. Informe o cliente na venda.",
        )
    document = NOT_CNPJ.sub("", (customer.document or "").upper())
    if not document:
        raise unprocessable(
            "fiscal_customer_document",
            "Cliente sem CPF ou CNPJ",
            "Informe o CPF ou o CNPJ do cliente no cadastro para emitir a NF-e.",
        )
    a = default_address(customer)
    if a is None or not (a.street and a.district and a.city and a.city_ibge_code and a.state):
        raise unprocessable(
            "fiscal_customer_address",
            "Cliente sem endereço completo",
            "Complete o endereço do cliente no cadastro (logradouro, bairro, cidade com o código IBGE e UF) "
            "para emitir a NF-e.",
        )
    ie = DIGITS.sub("", customer.state_registration or "")
    indicator = 9
    if customer.ie_indicator == "contributor":
        indicator = 1
        if not ie:
            raise unprocessable(
                "fiscal_customer_ie",
                "Cliente sem inscrição estadual",
                "O cliente é contribuinte do ICMS: informe a inscrição estadual no cadastro, "
                "ou mude o indicador da IE.",
            )
    elif customer.ie_indicator == "exempt":
        indicator = 2
    address: dict = {
        "xLgr": limit(a.street, 60),
        "nro": limit((a.number or "").strip() or "S/N", 60),
        "xBairro": limit(a.district, 60),
        "cMun": a.city_ibge_code,
        "xMun": limit(a.city, 60),
        "UF": a.state,
        "cPais": "1058",
        "xPais": "Brasil",
    }
    zip_code = DIGITS.sub("", a.zip_code or "")
    if zip_code:
        address["CEP"] = zip_code
    if (a.complement or "").strip():
        address["xCpl"] = limit(a.complement.strip(), 60)
    phone = DIGITS.sub("", customer.phone or customer.mobile or "")
    if len(phone) >= 10:
        address["fone"] = phone
    name = HOMOLOGATION_NAME if environment == "homologacao" else limit(customer.name, 60)
    d: dict = {"xNome": name, "enderDest": address, "indIEDest": indicator}
    d["CPF" if len(document) == 11 else "CNPJ"] = document
    if indicator == 1:
        d["IE"] = ie
    email = (customer.email or "").strip()
    if email and utf16_len(email) <= 60:
        d["email"] = email
    return d, indicator == 1


def lines_of(sale) -> list[Line]:
    out = []
    for item in sale.items.select_related("product").order_by("line"):
        p = item.product
        if p.kind != "product":
            continue
        gross = (item.quantity * amount_of(item.unit_price)).quantize(CENT, ROUND_HALF_UP)
        out.append(
            Line(
                sku=p.sku,
                description=item.description,
                unit=item.unit_code,
                barcode=p.barcode,
                ncm=p.ncm,
                cest=p.cest,
                cfop=p.cfop_default,
                csosn=p.cst_csosn,
                origin=p.origin,
                quantity=item.quantity,
                unit_price=amount_of(item.unit_price),
                gross=gross,
                discount=amount_of(item.discount_amount) + amount_of(item.apportioned_discount),
            )
        )
    return out


def nfe_body(doc_id, company, s: FiscalSettings, sale: Source, series: int, number: int, moment: datetime):
    """The body of POST /nfe for the products of the sale (or the parts of the order); the amount is
    its vNF"""
    destination, contributor = dest(sale.customer, s.nfe_environment)
    lines = sale.lines
    if not lines:
        noun = "A OS não tem peças" if sale.kind == "service_order" else "A venda não tem produtos"
        raise unprocessable(
            "fiscal_no_products",
            "Sem produtos",
            noun + ": a NF-e é das mercadorias (os serviços vão na NFS-e).",
        )
    said = []
    for x in lines:
        if len(DIGITS.sub("", x.ncm or "")) != 8:
            said.append(f"{x.sku}: sem NCM")
        if icms(x) is None:
            said.append(f"{x.sku}: CSOSN {x.csosn or ''} não emitido (use 102, 103, 300, 400, 500 ou 900)")
    if said:
        raise unprocessable(
            "fiscal_products",
            "Produtos sem os dados fiscais",
            "Complete o cadastro dos produtos para emitir a NF-e: " + "; ".join(said) + ".",
        )
    freight, other = sale.freight, sale.other
    apportion(freight, lines, "freight")
    apportion(other, lines, "other")
    interstate = (destination["enderDest"]["UF"] or "").upper() != (company.state or "").upper()
    gross = discount = Decimal(0)
    det = []
    for i, x in enumerate(lines):
        unit = limit((x.unit or "").strip() or "UN", 6)
        quantity = float(x.quantity.quantize(Decimal("0.0001")))
        price = float(x.unit_price)
        prod: dict = {
            "cProd": limit(x.sku, 60),
            "cEAN": gtin(x.barcode),
            "xProd": limit(x.description, 120),
            "NCM": DIGITS.sub("", x.ncm or ""),
            "CFOP": cfop(x, s, interstate),
            "uCom": unit,
            "qCom": quantity,
            "vUnCom": price,
            "vProd": money(x.gross),
            "cEANTrib": gtin(x.barcode),
            "uTrib": unit,
            "qTrib": quantity,
            "vUnTrib": price,
            "indTot": 1,
        }
        cest = DIGITS.sub("", x.cest or "")
        if len(cest) == 7:
            prod["CEST"] = cest
        if x.discount > 0:
            prod["vDesc"] = money(x.discount)
        if x.freight > 0:
            prod["vFrete"] = money(x.freight)
        if x.other > 0:
            prod["vOutro"] = money(x.other)
        det.append(
            {
                "nItem": i + 1,
                "prod": prod,
                "imposto": {
                    "ICMS": icms(x),
                    "PIS": {"PISOutr": {"CST": "49", "vBC": 0.0, "pPIS": 0.0, "vPIS": 0.0}},
                    "COFINS": {"COFINSOutr": {"CST": "49", "vBC": 0.0, "pCOFINS": 0.0, "vCOFINS": 0.0}},
                },
            }
        )
        gross += x.gross
        discount += x.discount
    total = gross - discount + freight + other
    if total <= 0:
        raise unprocessable("fiscal_no_products", "Sem produtos", "Os produtos da venda não têm valor.")
    zero = 0.0
    icms_tot = {
        "vBC": zero,
        "vICMS": zero,
        "vICMSDeson": zero,
        "vFCP": zero,
        "vBCST": zero,
        "vST": zero,
        "vFCPST": zero,
        "vFCPSTRet": zero,
        "vProd": money(gross),
        "vFrete": money(freight),
        "vSeg": zero,
        "vDesc": money(discount),
        "vII": zero,
        "vIPI": zero,
        "vIPIDevol": zero,
        "vPIS": zero,
        "vCOFINS": zero,
        "vOutro": money(other),
        "vNF": money(total),
    }
    presence = ind_pres(sale.channel)
    ibge = company.city_ibge_code or ""
    ide: dict = {
        "cUF": int(ibge[:2]),
        "natOp": limit(s.nfe_operation_nature, 60),
        "mod": 55,
        "serie": series,
        "nNF": number,
        "dhEmi": moment.astimezone(BRT).strftime("%Y-%m-%dT%H:%M:%S-03:00"),
        "tpNF": 1,
        "idDest": 2 if interstate else 1,
        "cMunFG": ibge,
        "tpImp": 1,
        "tpEmis": 1,
        "finNFe": 1,
        "indFinal": 0 if contributor else 1,
        "indPres": presence,
        "procEmi": 0,
        "verProc": "decisao.net",
    }
    if presence != 1:
        ide["indIntermed"] = 0
    det_pag, change = payments(sale, total)
    pag: dict = {"detPag": det_pag}
    if change > 0:
        pag["vTroco"] = money(change)
    notes = [SIMPLES_TEXT]
    if (s.nfe_additional_info or "").strip():
        notes.append(s.nfe_additional_info.strip())
    if (sale.notes or "").strip():
        notes.append(sale.notes.strip())
    notes.append(sale.label)
    inf: dict = {
        "versao": "4.00",
        "ide": ide,
        "emit": {"CNPJ": company.id, "CRT": crt(company.tax_regime)},
        "dest": destination,
        "det": det,
        "total": {"ICMSTot": icms_tot},
        "transp": {"modFrete": 0 if freight > 0 else 9},
        "pag": pag,
        "infAdic": {"infCpl": limit(" | ".join(notes), 5000)},
    }
    tech = django_settings
    if tech.FISCAL_TECH_CNPJ and tech.FISCAL_TECH_CONTACT and tech.FISCAL_TECH_EMAIL and tech.FISCAL_TECH_PHONE:
        inf["infRespTec"] = {
            "CNPJ": tech.FISCAL_TECH_CNPJ,
            "xContato": limit(tech.FISCAL_TECH_CONTACT, 60),
            "email": limit(tech.FISCAL_TECH_EMAIL, 60),
            "fone": DIGITS.sub("", tech.FISCAL_TECH_PHONE),
        }
    return {"ambiente": s.nfe_environment, "referencia": str(doc_id), "infNFe": inf}, total


def reserve_number(tenant: str, s: FiscalSettings) -> int:
    """The number of the next NF-e, with the settings locked: the lowest one of a rejected NF-e (or
    of one the ACBr API refused, never sent) not used since nor inutilized, else the next one"""
    series = str(s.nfe_series)
    mine = FiscalDocument.objects.of(tenant).filter(kind="nfe", environment=s.nfe_environment, series=series)
    used = set(mine.exclude(status__in=(REJECTED, FAILED)).values_list("number", flat=True))
    free = mine.filter(
        Q(status=REJECTED) | (Q(status=FAILED, acbr_id__isnull=True) & ~Q(messages__contains=[{"codigo": "timeout"}]))
    ).values_list("number", flat=True)
    # Nor a number inutilized (docs/11 §11.4)
    inutilized = FiscalEvent.objects.of(tenant).filter(
        kind="inutilization", environment=s.nfe_environment, series=s.nfe_series, status__in=("pending", "registered")
    )
    spans = list(inutilized.values_list("number_start", "number_end"))
    numbers = sorted(int(n) for n in set(free) - used if n and not any(start <= int(n) <= end for start, end in spans))
    if numbers:
        return numbers[0]
    column = "nfe_next_number_producao" if s.nfe_environment == "producao" else "nfe_next_number_homologacao"
    number = getattr(s, column)
    FiscalSettings.objects.filter(tenant_id=tenant).update(**{column: number + 1})
    return number


def load_sale(tenant, id_):
    from sales.models import SalesOrder

    return SalesOrder.objects.of(tenant).select_related("customer").filter(id=id_).first()


def load_order(tenant, id_):
    from services.models import ServiceOrder

    return ServiceOrder.objects.of(tenant).select_related("customer").filter(id=id_).first()


# What differs between the NF-e of a sale and the one of the parts of an order
SOURCES = {
    "sales_order": (load_sale, "completed", sale_source, "A venda já tem uma NF-e emitida ou em processamento."),
    "service_order": (load_order, "delivered", order_source, "A OS já tem uma NF-e emitida ou em processamento."),
}


class IssueNFe(View):
    """POST /v1/sales-orders/{id}/nfe (the products of a completed sale) and
    POST /v1/service-orders/{id}/nfe (the parts of a delivered order). 202 with the document:
    pending, or final if the ACBr API answered so."""

    openapi_response = "FiscalDocument"
    source = "sales_order"

    def post(self, request, id):
        loader, wanted, source_of, said = SOURCES[self.source]
        caller, tenant, source_id = access.start_with_id(request, "fiscal.issue", id)
        # The sale or the order of another company is not found, before anything else is said
        if loader(tenant, source_id) is None:
            raise problems.not_found()
        client = available()
        company = company_of(tenant)
        s = load(tenant)
        if not s.nfe_enabled:
            raise not_ready("A emissão de NF-e não está ligada em Configurações › Fiscal.")
        lacks = [NFE_MISSING[m] for m in missing(company, s, now()) if m in NFE_MISSING]
        if lacks:
            raise not_ready("Para emitir a NF-e, falta " + ", ".join(lacks) + ". Complete em Configurações › Fiscal.")
        synced(client, tenant, caller.user_id)
        doc_id = new_id()
        moment = now()
        exists = problems.conflict("fiscal_document_exists", said)
        try:
            with transaction.atomic():
                # The settings locked: the numbers of two NF-e at the same time do not clash
                s = load(tenant, lock=True)
                record = loader(tenant, source_id)
                if record.status != wanted:
                    raise invalid_status(record.status, "emitir a NF-e de")
                live = FiscalDocument.objects.of(tenant).filter(
                    source_type=self.source,
                    source_id=record.id,
                    kind="nfe",
                    status__in=(PENDING, AUTHORIZED, "cancelling"),
                )
                if live.exists():
                    raise exists
                src = source_of(record)
                check_plan(tenant, moment)
                number = reserve_number(tenant, s)
                body, total = nfe_body(doc_id, company, s, src, s.nfe_series, number, moment)
                FiscalDocument.objects.create(
                    tenant_id=tenant,
                    id=doc_id,
                    kind="nfe",
                    environment=s.nfe_environment,
                    source_type=self.source,
                    source_id=record.id,
                    source_code=record.code,
                    status=PENDING,
                    series=str(s.nfe_series),
                    number=str(number),
                    customer_name=record.customer.name,
                    amount=total,
                    request=body,
                    next_check_at=moment,
                    created_at=moment,
                    created_by=caller.user_id,
                    updated_at=moment,
                    updated_by=caller.user_id,
                )
        except IntegrityError:
            raise exists from None
        d = check(client, tenant, doc_id, caller.user_id, now())
        return json_response(view(d), 202)


class IssueOrderNFe(IssueNFe):
    source = "service_order"


# ---- following an NF-e


def nfe_status(status: str) -> str:
    return {
        "autorizado": AUTHORIZED,
        "encerrado": AUTHORIZED,
        "rejeitado": REJECTED,
        "denegado": DENIED,
        "cancelado": CANCELLED,
        "erro": FAILED,
    }.get(status, PENDING)


def apply_nfe(d: FiscalDocument, n: dict, moment: datetime) -> None:
    if n.get("id"):
        d.acbr_id = n["id"]
    before = d.status
    d.status = nfe_status(n.get("status", ""))
    if n.get("chave"):
        d.access_key = n["chave"]
    if n.get("serie"):
        d.series = str(n["serie"])
    if n.get("numero"):
        d.number = str(n["numero"])
    issued = parse_instant(n.get("data_emissao"))
    if issued is not None:
        d.issued_at = issued
    said = acbr.event_messages(n.get("autorizacao"))
    if said is not None:
        d.messages = said
    if d.status == AUTHORIZED and before != AUTHORIZED:
        d.authorized_at = moment
    if d.status == CANCELLED and d.cancelled_at is None:
        d.cancelled_at = moment


def apply_nfe_cancellation(d: FiscalDocument, event: dict, moment: datetime) -> None:
    said = acbr.event_messages(event)
    if said is not None:
        d.messages = said
    if event.get("status") == "registrado":
        d.status, d.cancelled_at = CANCELLED, moment
    elif event.get("status") in ("rejeitado", "erro"):
        d.status, d.cancel_requested_at, d.cancel_reason = AUTHORIZED, None, None


def check_nfe(client: acbr.Acbr, d: FiscalDocument, moment: datetime) -> None:
    """check for an NF-e: the first sending, the nota, its cancellation"""
    if d.status == PENDING and not d.acbr_id:
        apply_nfe(d, client.issue_nfe(d.request), moment)
    elif d.status == PENDING:
        apply_nfe(d, client.nfe(d.acbr_id), moment)
    else:
        apply_nfe_cancellation(d, client.nfe_cancellation(d.acbr_id), moment)


urlpatterns = [
    path("v1/sales-orders/<str:id>/nfe", IssueNFe.as_view()),
    path("v1/service-orders/<str:id>/nfe", IssueOrderNFe.as_view()),
]
