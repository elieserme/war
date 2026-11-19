"""
The rows every new company starts with (docs/02 §11), in the signup transaction and without
history: the system roles (each a Group with its Permissions), the units, the cash and bank
accounts, the payment methods and terms, the chart of accounts, the document numbering and the
head office with its warehouse.
"""

from django.contrib.auth.models import Group, Permission

from accounts import catalog
from accounts.models import Role
from core.ids import new_id
from core.models import DocumentSequence
from core.text import sao_paulo_today
from finance.models import FinancialAccount, FinancialCategory
from registers.models import PaymentMethod, PaymentTerm, Store, Unit, Warehouse

UNITS = [
    ("UN", "Unidade", 0),
    ("KG", "Quilograma", 3),
    ("G", "Grama", 0),
    ("L", "Litro", 3),
    ("ML", "Mililitro", 0),
    ("M", "Metro", 2),
    ("M2", "Metro quadrado", 2),
    ("CX", "Caixa", 0),
    ("PC", "Peça", 0),
    ("PAR", "Par", 0),
    ("HR", "Hora", 2),
]

ACCOUNTS = [("Caixa da loja", "cash"), ("Conta bancária", "checking"), ("Cartões a receber", "card_receivables")]

# name, kind, days to settle, installments, generates a receivable
METHODS = [
    ("Dinheiro", "cash", 0, 1, False),
    ("PIX", "pix", 0, 1, False),
    ("Cartão de débito", "debit_card", 1, 1, False),
    ("Cartão de crédito", "credit_card", 30, 12, False),
    ("Boleto", "bank_slip", 0, 1, True),
    ("Transferência", "bank_transfer", 0, 1, False),
    ("Crediário", "store_credit", 0, 12, True),
]

# The account of each kind of method
METHOD_ACCOUNTS = {
    "cash": "cash",
    "pix": "checking",
    "bank_transfer": "checking",
    "debit_card": "card_receivables",
    "credit_card": "card_receivables",
}

TERMS = [
    ("À vista", [(0, "100")]),
    ("30 dias", [(30, "100")]),
    ("30/60", [(30, "50"), (60, "50")]),
    ("30/60/90", [(30, "33.3334"), (60, "33.3333"), (90, "33.3333")]),
]

ROOTS = [("1", "Receitas", "income"), ("2", "Despesas", "expense")]

CATEGORIES = [
    ("1", "1.01", "Vendas de mercadorias", "gross_revenue"),
    ("1", "1.02", "Prestação de serviços", "gross_revenue"),
    ("1", "1.03", "Outras receitas", "other"),
    ("2", "2.01", "Compras de mercadorias", "cogs"),
    ("2", "2.02", "Fornecedores", "operating_expenses"),
    ("2", "2.03", "Salários", "operating_expenses"),
    ("2", "2.04", "Pró-labore", "operating_expenses"),
    ("2", "2.05", "Aluguel", "operating_expenses"),
    ("2", "2.06", "Energia", "operating_expenses"),
    ("2", "2.07", "Água", "operating_expenses"),
    ("2", "2.08", "Internet/Telefone", "operating_expenses"),
    ("2", "2.09", "Impostos (DAS)", "deductions"),
    ("2", "2.10", "Tarifas bancárias", "financial_expenses"),
    ("2", "2.11", "Taxas de cartão", "financial_expenses"),
    ("2", "2.12", "Marketing", "operating_expenses"),
    ("2", "2.13", "Manutenção", "operating_expenses"),
    ("2", "2.14", "Outras despesas", "other"),
]

SEQUENCES = [
    ("sales_order", "PV-"),
    ("sales_quote", "ORC-"),
    ("purchase_order", "PC-"),
    ("purchase_receipt", "REC-"),
    ("service_order", "OS-"),
    ("financial_title", "TIT-"),
    ("stock_transfer", "TRF-"),
    ("inventory_count", "INV-"),
]


def catalog_permissions() -> dict[str, Permission]:
    return {
        p.codename: p
        for p in Permission.objects.filter(content_type__app_label="accounts", content_type__model="catalog")
    }


def new_role(tx, code: str, name: str, description: str | None, codes, is_system: bool, id_=None) -> Role:
    """A role of the company and its Group (named by the company and the role id)"""
    id_ = id_ or new_id()
    group = Group.objects.create(name=f"{tx.tenant}/{id_}")
    known = catalog_permissions()
    group.permissions.set([known[c] for c in codes if c in known])
    return Role.objects.create(
        id=id_,
        tenant_id=tx.tenant,
        created_at=tx.now,
        created_by=tx.actor,
        updated_at=tx.now,
        updated_by=tx.actor,
        group=group,
        code=code,
        name=name,
        description=description,
        is_system=is_system,
    )


def stamps(tx) -> dict:
    return {
        "tenant_id": tx.tenant,
        "created_at": tx.now,
        "created_by": tx.actor,
        "updated_at": tx.now,
        "updated_by": tx.actor,
    }


def seed(tx, company) -> Role:
    """The seed of the company of tx; answers the owner role, for the first membership"""
    owner = None
    for code, name, description, codes in catalog.ROLES:
        role = new_role(tx, code, name, description, codes, True)
        if code == catalog.OWNER:
            owner = role
    Unit.objects.bulk_create([Unit(id=new_id(), code=c, description=d, decimals=n, **stamps(tx)) for c, d, n in UNITS])
    accounts = {}
    for name, kind in ACCOUNTS:
        accounts[kind] = FinancialAccount.objects.create(
            id=new_id(), name=name, kind=kind, opening_date=sao_paulo_today(), **stamps(tx)
        )
    PaymentMethod.objects.bulk_create(
        [
            PaymentMethod(
                id=new_id(),
                name=name,
                kind=kind,
                financial_account=accounts.get(METHOD_ACCOUNTS.get(kind, "")),
                days_to_settle=days,
                max_installments=installments,
                generates_receivable=receivable,
                allows_change=kind == "cash",
                sort_order=i + 1,
                **stamps(tx),
            )
            for i, (name, kind, days, installments, receivable) in enumerate(METHODS)
        ]
    )
    PaymentTerm.objects.bulk_create(
        [
            PaymentTerm(
                id=new_id(), name=name, installments=[{"days": d, "percent": p} for d, p in parts], **stamps(tx)
            )
            for name, parts in TERMS
        ]
    )
    roots = {}
    for code, name, kind in ROOTS:
        roots[code] = FinancialCategory.objects.create(
            id=new_id(), code=code, name=name, kind=kind, is_system=True, **stamps(tx)
        )
    FinancialCategory.objects.bulk_create(
        [
            FinancialCategory(
                id=new_id(),
                parent=roots[root],
                code=code,
                name=name,
                kind=roots[root].kind,
                dre_group=group,
                is_system=True,
                **stamps(tx),
            )
            for root, code, name, group in CATEGORIES
        ]
    )
    DocumentSequence.objects.bulk_create(
        [DocumentSequence(tenant_id=tx.tenant, key=key, prefix=prefix) for key, prefix in SEQUENCES]
    )
    store = Store.objects.create(
        id=new_id(), name="MATRIZ", cnpj=company.id if len(company.id) == 14 else None, **stamps(tx)
    )
    Warehouse.objects.create(id=new_id(), store=store, code="D01", name="Principal", is_default=True, **stamps(tx))
    return owner
