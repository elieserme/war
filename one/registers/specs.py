"""The specs of the registers, as the Go API's registers/registers.go"""

from core import problems, resources
from core.hooks import NoHooks
from core.spec import NOT_BLANK, NOT_NULL, Child, F, Kind, Spec, Transform, max_len, maximum, minimum, pattern
from core.text import is_valid_cnpj
from registers import models

NAME = F("name").with_(NOT_BLANK, max_len(255)).as_(Transform.UPPER)


class StoreHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """A branch may have its own CNPJ; when given, it must be valid"""
        cnpj = record.get("cnpj")
        if cnpj and not is_valid_cnpj(cnpj):
            raise problems.invalid("cnpj", "CNPJ inválido.")

    def after_create(self, tx, record):
        """A new or restored store fits the plan, and gets its default warehouse when it has none"""
        check_stores(tx)
        if models.Warehouse.objects.of(tx.tenant).filter(store_id=record.id).exists():
            return
        warehouse = WAREHOUSE.empty()
        warehouse.set("storeId", record.id)
        warehouse.set("code", next_warehouse_code(tx))
        warehouse.set("name", "Principal")
        warehouse.set("isDefault", True)
        resources.insert(tx, warehouse)

    def before_delete(self, tx, record):
        """The warehouses go with the store, when they never had stock (the FKs keep the others: 409)"""
        for id_ in (
            models.Warehouse.objects.of(tx.tenant)
            .filter(store_id=record.id)
            .order_by("id")
            .values_list("id", flat=True)
        ):
            warehouse = resources.find(WAREHOUSE, tx.tenant, id_, lock=True)
            if warehouse is not None:
                resources.delete(tx, warehouse)


def check_stores(tx) -> None:
    """The stores fit the plan of the company (docs/10 §3.3)"""
    from billing.service import check_stores as fits

    fits(tx.tenant)


def has_stock(tenant: str, warehouse) -> bool:
    """The warehouse still has a balance (docs/04 §4)"""
    from stock.service import has_stock as balance_of

    return balance_of(tenant, warehouse)


def next_warehouse_code(tx) -> str:
    """D01, D02, ...: the first code no warehouse of the company uses"""
    used = set(models.Warehouse.objects.of(tx.tenant).values_list("code", flat=True))
    n = 1
    while f"D{n:02d}" in used:
        n += 1
    return f"D{n:02d}"


class WarehouseHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        """The store exists; a new default replaces the previous one of the store"""
        store = record.get("storeId")
        if not models.Store.objects.of(tx.tenant).filter(id=store).exists():
            raise problems.invalid("storeId", "Loja não encontrada.")
        if existing is not None and existing.get("isDefault") and not record.get("isDefault"):
            raise problems.invalid("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.")
        if record.get("isDefault"):
            others = models.Warehouse.objects.of(tx.tenant).filter(store_id=store, is_default=True)
            if record.id:
                others = others.exclude(id=record.id)
            for id_ in others.order_by("id").values_list("id", flat=True):
                other = resources.find(WAREHOUSE, tx.tenant, id_, lock=True)
                if other is not None:
                    unset = other.clone()
                    unset.set("isDefault", False)
                    resources.keep(other, unset)
                    resources.write(tx, other, unset)

    def before_delete(self, tx, record):
        """Never the default, nor one with stock; one with movements is kept by the FKs (409)"""
        if record.get("isDefault"):
            raise problems.conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.")
        if has_stock(tx.tenant, record.id):
            raise problems.conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.")


STORE = Spec(
    entity="Store",
    model=models.Store,
    permission="stores",
    fields=[NAME, F("cnpj").as_(Transform.CNPJ), F("openingHours").with_(max_len(500))],
    hooks=StoreHooks(),
)

UNIT = Spec(
    entity="Unit",
    model=models.Unit,
    permission="units",
    fields=[
        F("code").with_(NOT_BLANK, max_len(10)).as_(Transform.TRIM_UPPER),
        F("description").with_(NOT_BLANK, max_len(255)),
        F("decimals", Kind.SMALLINT).with_(minimum(0), maximum(4)).value(0),
    ],
    search=["code", "description"],
)

BRAND = Spec(
    entity="Brand",
    model=models.Brand,
    permission="brands",
    fields=[NAME],
    children=[Child(name="models", model=models.BrandModel, parent_attr="brand", fields=[NAME])],
)

COLOR = Spec(
    entity="Color",
    model=models.Color,
    permission="colors",
    fields=[
        NAME,
        # #rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it
        F("rgb").with_(pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})")),
    ],
)

WAREHOUSE = Spec(
    entity="Warehouse",
    model=models.Warehouse,
    permission="warehouses",
    fields=[
        F("storeId", Kind.UUID, attr="store_id").with_(NOT_NULL),
        F("code").with_(NOT_BLANK, max_len(20)).as_(Transform.TRIM_UPPER),
        F("name").with_(NOT_BLANK, max_len(255)),
        F("isDefault", Kind.BOOL).value(False),
        F("allowSale", Kind.BOOL).value(True),
        F("active", Kind.BOOL).value(True),
    ],
    search=["code", "name"],
    hooks=WarehouseHooks(),
)
