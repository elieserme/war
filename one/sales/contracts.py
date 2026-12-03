"""
The contract of the sale and the contract of the provision of services of the service order
(docs/04 §8.1), as the Go API's internal/contracts. Each company may personalize the text of each
one (a ContractTemplate of the kind sale or service_order, one per kind, contract_templates.*);
without one, the text of the platform (DEFAULTS) is used. The text takes fields, as
{{cliente.nome}}, filled by the API with the data of the document when it is printed (the print
of the sale and of the order answer contract, the name and the text filled), so the contract comes
out personalized and every client prints the same.

The text is plain: a line that starts with "# " is a title, **x** is bold and an empty line ends a
paragraph. A field unknown to its kind is refused when the text is saved; one without a value in
the document is filled with a line to be completed by hand.
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from datetime import date, datetime
from decimal import ROUND_HALF_UP, Decimal

from django.db.models import Case, When
from django.urls import path
from django.views import View

from accounts.models import Company
from core import access, problems
from core.hooks import NoHooks
from core.http import ok
from core.resources import routes
from core.spec import NOT_BLANK, NOT_NULL, F, Spec, max_len, pattern
from core.text import SAO_PAULO
from registers.models import Partner, PartnerAddress, Store
from sales import models

SALE, SERVICE_ORDER = models.CONTRACT_KINDS
MAX_BODY = 50000
# What a field without a value prints
BLANK = "________________"


class TemplateHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """The kind does not change; the fields of the text are those of the kind"""
        kind = record.get("kind")
        if existing is not None and existing.get("kind") != kind:
            raise problems.invalid("kind", "O tipo do contrato não muda: exclua este e personalize o outro.")
        record.set("name", (record.get("name") or "").strip())
        body = (record.get("body") or "").replace("\r\n", "\n").strip()
        record.set("body", body)
        if missing := unknown(kind, body):
            raise problems.invalid("body", f"Campo desconhecido no contrato: {', '.join(missing)}.")


TEMPLATE = Spec(
    entity="ContractTemplate",
    model=models.ContractTemplate,
    permission="contract_templates",
    fields=[
        # sale or service_order: one of each per company
        F("kind").with_(NOT_NULL, pattern("|".join(models.CONTRACT_KINDS))),
        # The title of the contract (printed above it)
        F("name").with_(NOT_BLANK, max_len(255)),
        # The text, with the fields of its kind ({{cliente.nome}}...)
        F("body").with_(NOT_BLANK, max_len(MAX_BODY)),
    ],
    search=["name"],
    hooks=TemplateHooks(),
)


@dataclass(frozen=True)
class Field:
    """A field the text of a contract takes; kinds None: both"""

    key: str
    label: str
    example: str
    kinds: tuple[str, ...] | None = None

    def of(self, kind: str) -> bool:
        return self.kinds is None or kind in self.kinds


ORDER_ONLY = (SERVICE_ORDER,)
SALE_ONLY = (SALE,)

# The fields of the contracts, in the order the editor offers them
FIELDS = [
    Field("cliente.nome", "Nome do cliente", "Maria da Silva"),
    Field("cliente.documento", "CPF ou CNPJ do cliente", "CPF 123.456.789-09"),
    Field("cliente.rg_ie", "Inscrição estadual do cliente", "123.456.789.110"),
    Field("cliente.endereco", "Endereço do cliente", "Rua das Flores, 100 — Centro — São Paulo/SP"),
    Field("cliente.telefone", "Telefone do cliente", "(11) 98765-4321"),
    Field("cliente.email", "E-mail do cliente", "maria@exemplo.com.br"),
    Field("empresa.nome", "Razão social da empresa", "Assistência Exemplo Ltda"),
    Field("empresa.fantasia", "Nome fantasia da empresa", "Assistência Exemplo"),
    Field("empresa.documento", "CNPJ ou CPF da empresa", "CNPJ 12.345.678/0001-95"),
    Field("empresa.endereco", "Endereço da empresa", "Av. Brasil, 500 — Centro — São Paulo/SP"),
    Field("empresa.telefone", "Telefone da empresa", "(11) 3333-4444"),
    Field("empresa.email", "E-mail da empresa", "contato@exemplo.com.br"),
    Field("empresa.cidade", "Cidade da empresa", "São Paulo/SP"),
    Field("loja.nome", "Loja", "Loja Centro"),
    Field("data", "Data da impressão", "03/12/2026"),
    Field("data_extenso", "Data da impressão por extenso", "3 de dezembro de 2026"),
    Field("os.numero", "Número da OS", "OS-000123", ORDER_ONLY),
    Field("os.abertura", "Data de abertura da OS", "03/12/2026 14:30", ORDER_ONLY),
    Field("os.previsao", "Previsão de entrega da OS", "10/12/2026", ORDER_ONLY),
    Field("os.equipamentos", "Equipamentos deixados", "Celular Samsung Galaxy A54 (série R58N123)", ORDER_ONLY),
    Field("os.problema", "Problema relatado", "Não liga", ORDER_ONLY),
    Field("os.garantia_dias", "Dias de garantia", "90", ORDER_ONLY),
    Field("os.total", "Valor total da OS", "R$ 350,00", ORDER_ONLY),
    Field("os.total_extenso", "Valor total da OS por extenso", "trezentos e cinquenta reais", ORDER_ONLY),
    Field("venda.numero", "Número da venda", "PV-000123", SALE_ONLY),
    Field("venda.data", "Data de emissão da venda", "03/12/2026", SALE_ONLY),
    Field("venda.entrega", "Data de entrega da venda", "10/12/2026", SALE_ONLY),
    Field("venda.itens", "Itens da venda", "1 UN Geladeira Frost Free 450 L", SALE_ONLY),
    Field("venda.pagamento", "Forma de pagamento da venda", "Cartão de crédito em 10x: R$ 3.500,00", SALE_ONLY),
    Field("venda.total", "Valor total da venda", "R$ 3.500,00", SALE_ONLY),
    Field("venda.total_extenso", "Valor total da venda por extenso", "três mil e quinhentos reais", SALE_ONLY),
]


def fields_of(kind: str) -> list[Field]:
    return [f for f in FIELDS if f.of(kind)]


FIELD = re.compile(r"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")


def unknown(kind: str, body: str) -> list[str]:
    """The fields of the text the kind does not have, as written"""
    keys = {f.key for f in fields_of(kind)}
    found: list[str] = []
    for match in FIELD.finditer(body):
        if match.group(1).lower() not in keys and match.group(0) not in found:
            found.append(match.group(0))
    return found


def render(body: str, values: dict[str, str]) -> str:
    """The text with each field replaced by its value; a field without one, by BLANK"""

    def value(match: re.Match) -> str:
        return (values.get(match.group(1).lower()) or "").strip() or BLANK

    return FIELD.sub(value, body)


SERVICE_ORDER_BODY = """# Contrato de prestação de serviços

Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante CONTRATADA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante CONTRATANTE, firmam o presente contrato de prestação de serviços, referente à ordem de serviço **{{os.numero}}**, aberta em {{os.abertura}}, nas condições a seguir.

**1. Objeto.** A CONTRATADA recebe para diagnóstico e reparo o(s) equipamento(s) {{os.equipamentos}}, com o problema relatado pelo CONTRATANTE: {{os.problema}}. O estado de conservação, os acessórios deixados e as respostas do questionário de entrada constam desta ordem de serviço e foram conferidos pelo CONTRATANTE.

**2. Orçamento.** O serviço só é executado depois de aprovado o orçamento pelo CONTRATANTE. Não aprovado o orçamento, o equipamento é devolvido no estado em que foi recebido, podendo ser cobrada a taxa de diagnóstico informada no balcão.

**3. Prazo.** A previsão de entrega é {{os.previsao}}, podendo ser alterada pela espera de peças ou por defeitos não aparentes na entrada, com aviso ao CONTRATANTE.

**4. Dados e acessórios.** A CONTRATADA não se responsabiliza por dados, arquivos e programas armazenados no equipamento, cabendo ao CONTRATANTE a sua cópia de segurança, nem por acessórios que não constem desta ordem de serviço.

**5. Garantia.** O serviço executado e as peças trocadas têm garantia de {{os.garantia_dias}} dias a partir da entrega, que não cobre mau uso, quedas, contato com líquidos, oxidação ou a violação do equipamento por terceiros.

**6. Retirada.** Concluído o serviço ou recusado o orçamento, o CONTRATANTE será avisado e deverá retirar o equipamento em até 90 dias, apresentando esta ordem de serviço. Após esse prazo, o equipamento poderá ser considerado abandonado e ter a destinação prevista em lei.

**7. Pagamento.** O valor do serviço e das peças é pago na retirada do equipamento, salvo outra condição combinada nesta ordem de serviço.

**8. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}."""  # noqa: E501

SALE_BODY = """# Contrato de compra e venda

Pelo presente instrumento, de um lado **{{empresa.nome}}**, {{empresa.documento}}, com endereço em {{empresa.endereco}}, doravante VENDEDORA, e de outro lado **{{cliente.nome}}**, {{cliente.documento}}, residente em {{cliente.endereco}}, telefone {{cliente.telefone}}, doravante COMPRADOR, firmam o presente contrato de compra e venda, referente à venda **{{venda.numero}}**, de {{venda.data}}, nas condições a seguir.

**1. Objeto.** A VENDEDORA vende ao COMPRADOR os produtos e serviços relacionados nesta venda: {{venda.itens}}.

**2. Preço e pagamento.** O valor total é de {{venda.total}} ({{venda.total_extenso}}), pago da seguinte forma: {{venda.pagamento}}. O atraso no pagamento de uma parcela sujeita o COMPRADOR a multa de 2% e juros de 1% ao mês sobre o valor em atraso.

**3. Entrega.** Os produtos são entregues ao COMPRADOR na data combinada ({{venda.entrega}}), que confere o seu estado no recebimento.

**4. Garantia.** Os produtos têm a garantia legal prevista no Código de Defesa do Consumidor e, quando houver, a garantia do fabricante, que não cobrem o mau uso, a instalação inadequada ou a violação por terceiros.

**5. Trocas e devoluções.** As trocas e devoluções seguem o Código de Defesa do Consumidor e a política da VENDEDORA informada no momento da venda.

**6. Foro.** Fica eleito o foro da comarca de {{empresa.cidade}} para dirimir as questões deste contrato.

E, por estarem de acordo, as partes assinam o presente contrato.

{{empresa.cidade}}, {{data_extenso}}."""  # noqa: E501


@dataclass(frozen=True)
class Default:
    kind: str
    name: str
    body: str


# The texts of the platform, kept the same in the Go API's internal/contracts/defaults.go
DEFAULTS = [
    Default(SALE, "Contrato de compra e venda", SALE_BODY),
    Default(SERVICE_ORDER, "Contrato de prestação de serviços", SERVICE_ORDER_BODY),
]


def default_of(kind: str) -> Default:
    return next((d for d in DEFAULTS if d.kind == kind), Default(kind, "", ""))


def of(tenant: str, kind: str) -> tuple[str, str]:
    """The contract of the kind the company uses: its own, or the default"""
    own = models.ContractTemplate.objects.of(tenant).filter(kind=kind).values_list("name", "body").first()
    if own is None:
        d = default_of(kind)
        return d.name, d.body
    return own


def filled(tenant: str, kind: str, values: dict[str, str]) -> dict:
    """The contract of the kind, filled with the values: what the print answers"""
    name, body = of(tenant, kind)
    return {"kind": kind, "name": name, "body": render(body, values)}


# The values of the fields the documents share: the company, the store, the customer and the date

MONTHS = [
    "janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro",
    "novembro", "dezembro",
]  # fmt: skip


def today(now: datetime, values: dict) -> None:
    """data and data_extenso, the day of now in São Paulo"""
    day = now.astimezone(SAO_PAULO)
    values["data"] = day.strftime("%d/%m/%Y")
    values["data_extenso"] = f"{day.day} de {MONTHS[day.month - 1]} de {day.year}"


def day(value) -> str:
    """dd/mm/aaaa of a date or an instant (in São Paulo)"""
    if isinstance(value, datetime):
        return value.astimezone(SAO_PAULO).strftime("%d/%m/%Y")
    if isinstance(value, date):
        return value.strftime("%d/%m/%Y")
    return ""


def moment(value) -> str:
    """dd/mm/aaaa hh:mm of an instant, in São Paulo"""
    return value.astimezone(SAO_PAULO).strftime("%d/%m/%Y %H:%M") if isinstance(value, datetime) else ""


def money(value) -> str:
    """R$ 1.234,56"""
    amount = Decimal(value or 0).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
    integer, fraction = f"{abs(amount):.2f}".split(".")
    grouped = f"{int(integer):,}".replace(",", ".")
    return f"{'-' if amount < 0 else ''}R$ {grouped},{fraction}"


def document(text: str | None) -> str:
    """'CPF 123.456.789-09' or 'CNPJ 12.345.678/0001-95'"""
    d = text or ""
    if len(d) == 11:
        return f"CPF {d[:3]}.{d[3:6]}.{d[6:9]}-{d[9:]}"
    if len(d) == 14:
        return f"CNPJ {d[:2]}.{d[2:5]}.{d[5:8]}/{d[8:12]}-{d[12:]}"
    return d


def phone(text: str | None) -> str:
    """(11) 98765-4321 for the 10 or 11 digits of a phone of Brazil, else as stored"""
    p = (text or "").strip()
    if len(p) == 10:
        return f"({p[:2]}) {p[2:6]}-{p[6:]}"
    if len(p) == 11:
        return f"({p[:2]}) {p[2:7]}-{p[7:]}"
    return p


def _t(value) -> str:
    return (value or "").strip()


def city(name, state) -> str:
    return f"{_t(name)}/{_t(state)}" if _t(name) and _t(state) else _t(name)


def address(street, number, complement, district, city_name, state) -> str:
    """'Rua X, 10, apto 2 — Bairro — Cidade/UF'"""
    parts = []
    line = _t(street)
    if line and _t(number):
        line += ", " + _t(number)
    if line and _t(complement):
        line += ", " + _t(complement)
    if line:
        parts.append(line)
    if _t(district):
        parts.append(_t(district))
    if place := city(city_name, state):
        parts.append(place)
    return " — ".join(parts)


def company(tenant: str, values: dict) -> None:
    """The empresa.* fields"""
    c = Company.objects.filter(id=tenant).first()
    if c is None:
        return
    values["empresa.nome"] = c.legal_name
    values["empresa.fantasia"] = c.trade_name
    values["empresa.documento"] = document(c.id)
    values["empresa.endereco"] = address(c.street, c.number, c.complement, c.district, c.city, c.state)
    values["empresa.telefone"] = phone(c.phone)
    values["empresa.email"] = _t(c.email)
    values["empresa.cidade"] = city(c.city, c.state)


def store(tenant: str, store_id, values: dict) -> None:
    """loja.nome"""
    if store_id:
        values["loja.nome"] = Store.objects.of(tenant).filter(id=store_id).values_list("name", flat=True).first() or ""


def customer(tenant: str, partner_id, values: dict) -> None:
    """The cliente.* fields of the partner: its register and its main address (the default one, else
    the first)"""
    p = Partner.objects.of(tenant).filter(id=partner_id).first() if partner_id else None
    if p is None:
        return
    values["cliente.nome"] = p.name
    values["cliente.documento"] = document(p.document)
    values["cliente.rg_ie"] = _t(p.state_registration)
    values["cliente.email"] = _t(p.email)
    values["cliente.telefone"] = phone(p.mobile) or phone(p.phone)
    a = (
        PartnerAddress.objects.of(tenant)
        .filter(partner_id=p.id)
        .order_by("-is_default", Case(When(kind="main", then=0), default=1), "id")
        .first()
    )
    if a is not None:
        values["cliente.endereco"] = address(a.street, a.number, a.complement, a.district, a.city, a.state)


class Defaults(View):
    """The texts of the platform and the fields of each kind, for the editor"""

    openapi_response = "[ContractTemplateDefault]"

    def get(self, request):
        access.start(request, TEMPLATE.action("read"))
        return ok(
            [
                {
                    "kind": d.kind,
                    "name": d.name,
                    "body": d.body,
                    "fields": [{"key": f.key, "label": f.label, "example": f.example} for f in fields_of(d.kind)],
                }
                for d in DEFAULTS
            ]
        )


urlpatterns = [
    path("v1/contract-templates/defaults", Defaults.as_view()),
    *routes("contract-templates", TEMPLATE),
]
