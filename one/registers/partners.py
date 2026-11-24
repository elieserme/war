"""
Customers and/or suppliers, person (CPF) or company (CNPJ), with their addresses and contacts
(docs/03 §4). The document is optional, unique and kept without punctuation. From the Go API's
registers/partners.go.
"""

from django.urls import path

from core import access, problems, resources
from core.hooks import NoHooks
from core.http import ok, origin_of
from core.resources import View
from core.spec import (
    EMAIL,
    NOT_BLANK,
    NOT_NULL,
    PAST,
    Child,
    Dec,
    F,
    Kind,
    Spec,
    Transform,
    decimal_min,
    digits,
    elements,
    max_len,
    pattern,
)
from core.text import STATES, is_valid_cnpj, is_valid_cpf, only_digits
from registers import models

PARTNER_STATES = "|".join(STATES)

ADDRESS_FIELDS = [
    F("kind").with_(NOT_NULL, pattern("main|billing|shipping|other")).or_("main"),
    F("zipCode").with_(pattern("[0-9]{8}", "CEP deve ter 8 dígitos.")).as_(Transform.DIGITS),
    F("street").with_(NOT_BLANK, max_len(255)),
    F("number").with_(max_len(20)),
    F("complement").with_(max_len(255)),
    F("district").with_(max_len(255)),
    F("city").with_(NOT_BLANK, max_len(255)),
    F("cityIbgeCode").with_(pattern("[0-9]{7}")),
    F("state").with_(NOT_NULL, pattern(PARTNER_STATES, "UF inválida.")).as_(Transform.TRIM_UPPER),
    F("country").with_(NOT_NULL, pattern("[A-Z]{2}")).or_("BR"),
    F("isDefault", Kind.BOOL).value(False),
]

CONTACT_FIELDS = [
    F("name").with_(NOT_BLANK, max_len(255)),
    F("role").with_(max_len(255)),
    F("email").with_(EMAIL, max_len(255)).as_(Transform.EMAIL),
    F("phone").with_(max_len(20)),
    F("notes").with_(max_len(5000)),
]


class PartnerHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if not record.get("isCustomer") and not record.get("isSupplier"):
            raise problems.invalid("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.")
        document = record.get("document")
        if document:
            if record.get("personType") == "individual":
                if not is_valid_cpf(document):
                    raise problems.invalid("document", "CPF inválido.")
            elif not is_valid_cnpj(document):
                raise problems.invalid("document", "CNPJ inválido.")
        term = record.get("defaultPaymentTermId")
        if term is not None and not models.PaymentTerm.objects.of(tx.tenant).filter(id=term).exists():
            raise problems.invalid("defaultPaymentTermId", "Condição de pagamento não encontrada.")
        if sum(1 for a in record.children.get("addresses", []) if a.get("isDefault")) > 1:
            raise problems.invalid("addresses", "Só um endereço pode ser o padrão.")

    def present(self, caller, record, view):
        """The default address first"""
        view["addresses"].sort(key=lambda a: 0 if a.get("isDefault") is True else 1)


PARTNER = Spec(
    entity="Partner",
    model=models.Partner,
    permission="partners",
    fields=[
        F("code").with_(max_len(50)),
        # individual = PF (CPF), company = PJ (CNPJ)
        F("personType").with_(NOT_NULL, pattern("individual|company")),
        F("document").as_(Transform.DIGITS),
        # The name or legal name
        F("name").with_(NOT_BLANK, max_len(255)),
        F("tradeName").with_(max_len(255)),
        F("stateRegistration").with_(max_len(30)),
        F("ieIndicator").with_(NOT_NULL, pattern("contributor|exempt|non_contributor")).or_("non_contributor"),
        F("municipalRegistration").with_(max_len(30)),
        F("birthDate", Kind.DATE).with_(PAST),
        F("email").with_(EMAIL, max_len(255)).as_(Transform.EMAIL),
        F("phone").with_(max_len(20)),
        F("mobile").with_(max_len(20)),
        F("whatsapp").with_(max_len(20)),
        F("isCustomer", Kind.BOOL).value(True),
        F("isSupplier", Kind.BOOL).value(False),
        Dec("creditLimit", 2).with_(decimal_min("0"), digits(13, 2)).value("0"),
        F("defaultPaymentTermId", Kind.UUID, attr="default_payment_term_id"),
        F("notes").with_(max_len(5000)),
        F("tags", Kind.TEXT_LIST).with_(elements(True, 50)).or_empty(),
        F("active", Kind.BOOL).value(True),
    ],
    # Items without id are created, missing ones are deleted (docs/04 §5)
    children=[
        Child("addresses", models.PartnerAddress, "partner", ADDRESS_FIELDS, rules=(max_len(50),)),
        Child("contacts", models.PartnerContact, "partner", CONTACT_FIELDS, rules=(max_len(50),)),
    ],
    search=["name", "tradeName", "document", "email", "phone", "mobile"],
    hooks=PartnerHooks(),
    # The desktop creates customers offline and sends them again until it gets an answer
    client_ids=True,
)


class Lookup(View):
    """The partner of a CPF or CNPJ, with or without punctuation"""

    def get(self, request):
        caller = access.authenticate(request)
        caller.require(PARTNER.action("read"))
        document = only_digits(origin_of(request).param("document") or "")
        if not document:
            raise problems.invalid("document", "Informe o documento.")
        tenant = caller.company()
        instance = models.Partner.objects.of(tenant).filter(document=document).first()
        if instance is None:
            raise problems.not_found()
        record = resources.from_instance(PARTNER, instance)
        resources.load_children(PARTNER, tenant, [record])
        return ok(resources.present(caller, record))


class Summary(View):
    """What the company did with the partner (docs/04 §5): completed sales, confirmed receipts,
    what is still to receive and pay (and how much of it is overdue), and the service orders not
    yet delivered"""

    def get(self, request, id):
        from django.db.models import Count, ExpressionWrapper, Max, Q, Sum
        from django.db.models import DecimalField as Decimals
        from django.db.models import F as Col

        from core.json import scaled
        from core.spec import Kind, to_json
        from core.text import sao_paulo_today
        from finance.models import FinancialInstallment
        from finance.service import amount, cents
        from purchases.models import PurchaseReceipt
        from sales.models import SalesOrder
        from services.models import ServiceOrder

        _, tenant, id_ = access.start_with_id(request, PARTNER.action("read"), id)
        if not resources.exists(PARTNER, tenant, id_):
            raise problems.not_found()

        def money(value):
            return scaled(cents(amount(value)), 2)

        sales = (
            SalesOrder.objects.of(tenant)
            .filter(customer_id=id_, status="completed")
            .aggregate(total=Sum("total"), count=Count("id"), last=Max("completed_at"))
        )
        receipts = (
            PurchaseReceipt.objects.of(tenant)
            .filter(supplier_id=id_, status="confirmed")
            .aggregate(total=Sum("total"), count=Count("id"))
        )
        left = ExpressionWrapper(
            Col("amount") - Col("paid_amount"), output_field=Decimals(max_digits=15, decimal_places=2)
        )
        receivable = Q(title__kind="receivable")
        open_ = (
            FinancialInstallment.objects.of(tenant)
            .filter(title__partner_id=id_, status__in=("open", "partial"))
            .aggregate(
                receivable=Sum(left, filter=receivable),
                overdue=Sum(left, filter=receivable & Q(due_date__lt=sao_paulo_today())),
                payable=Sum(left, filter=Q(title__kind="payable")),
            )
        )
        services = (
            ServiceOrder.objects.of(tenant)
            .filter(customer_id=id_)
            .exclude(status__in=("delivered", "cancelled"))
            .count()
        )
        return ok(
            {
                "partnerId": str(id_),
                "totalSold": money(sales["total"]),
                "salesCount": sales["count"],
                "lastSaleAt": to_json(Kind.INSTANT, sales["last"]),
                "totalPurchased": money(receipts["total"]),
                "receiptsCount": receipts["count"],
                "openReceivable": money(open_["receivable"]),
                "overdueReceivable": money(open_["overdue"]),
                "openPayable": money(open_["payable"]),
                "openServiceOrders": services,
            }
        )


def urls() -> list:
    return [
        path("v1/partners/lookup", Lookup.as_view()),
        path("v1/partners/<str:id>/summary", Summary.as_view()),
        *resources.routes("partners", PARTNER),
    ]
