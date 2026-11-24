"""The registers of the catalog (docs/03 §5, §6): stores, units, brands and their models, colors, warehouses"""

from django.contrib.postgres.fields import ArrayField
from django.db import models
from django.db.models import Q
from djmoney.models.fields import MoneyField

from core.models import TenantModel


class Store(TenantModel):
    name = models.CharField(max_length=255)
    cnpj = models.CharField(max_length=14, null=True, blank=True)
    # Free text printed on the service orders and the quotes, e.g. "Seg a sex 8h às 18h"
    opening_hours = models.CharField(max_length=500, null=True, blank=True)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "name"], name="uq_store_name")]

    def __str__(self):
        return self.name


class Unit(TenantModel):
    code = models.CharField(max_length=10)
    description = models.CharField(max_length=255)
    decimals = models.SmallIntegerField(default=0)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "code"], name="uq_unit_code")]

    def __str__(self):
        return self.code


class Brand(TenantModel):
    name = models.CharField(max_length=255)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "name"], name="uq_brand_name")]

    def __str__(self):
        return self.name


class BrandModel(TenantModel):
    brand = models.ForeignKey(Brand, models.CASCADE, related_name="models")
    name = models.CharField(max_length=255)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "brand", "name"], name="uq_brand_model_name")]

    def __str__(self):
        return self.name


class Color(TenantModel):
    name = models.CharField(max_length=255)
    rgb = models.CharField(max_length=9, null=True, blank=True)

    class Meta:
        constraints = [models.UniqueConstraint(fields=["tenant", "name"], name="uq_color_name")]

    def __str__(self):
        return self.name


class Warehouse(TenantModel):
    store = models.ForeignKey(Store, models.PROTECT, related_name="warehouses")
    code = models.CharField(max_length=20)
    name = models.CharField(max_length=255)
    is_default = models.BooleanField(default=False)
    allow_sale = models.BooleanField(default=True)
    active = models.BooleanField(default=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "code"], name="uq_warehouse_code"),
            models.UniqueConstraint(
                fields=["tenant", "store"], condition=Q(is_default=True), name="uq_warehouse_default"
            ),
        ]

    def __str__(self):
        return f"{self.code} {self.name}"


class ProductCategory(TenantModel):
    """A category of the catalog, in a tree of at most 3 levels, with an image"""

    parent = models.ForeignKey("self", models.PROTECT, null=True, blank=True, related_name="children")
    name = models.CharField(max_length=255)
    slug = models.CharField(max_length=255)
    description = models.CharField(max_length=5000, null=True, blank=True)
    image_path = models.CharField(max_length=500, null=True, blank=True)
    sort_order = models.IntegerField(default=0)
    active = models.BooleanField(default=True)

    class Meta:
        verbose_name_plural = "product categories"
        constraints = [models.UniqueConstraint(fields=["tenant", "slug"], name="uq_product_category_slug")]

    def __str__(self):
        return self.name


def money(places: int, **options):
    return MoneyField(max_digits=15, decimal_places=places, default_currency="BRL", **options)


class Product(TenantModel):
    """A product or service of the catalog: the prices and costs are money (django-money)"""

    kind = models.CharField(max_length=20, default="product")
    sku = models.CharField(max_length=60)
    barcode = models.CharField(max_length=14, null=True, blank=True)
    name = models.CharField(max_length=255)
    description = models.CharField(max_length=5000, null=True, blank=True)
    category = models.ForeignKey(ProductCategory, models.PROTECT, null=True, blank=True, related_name="products")
    brand = models.ForeignKey(Brand, models.PROTECT, null=True, blank=True, related_name="products")
    unit = models.ForeignKey(Unit, models.PROTECT, related_name="products")
    image_path = models.CharField(max_length=500, null=True, blank=True)
    cost_price = money(4, default=0)
    average_cost = money(4, default=0)
    sale_price = money(2, default=0)
    promo_price = money(2, null=True, blank=True)
    promo_starts_at = models.DateTimeField(null=True, blank=True)
    promo_ends_at = models.DateTimeField(null=True, blank=True)
    markup_percent = models.DecimalField(max_digits=7, decimal_places=4, null=True, blank=True)
    controls_stock = models.BooleanField(default=True)
    min_stock = models.DecimalField(max_digits=15, decimal_places=4, default=0)
    max_stock = models.DecimalField(max_digits=15, decimal_places=4, null=True, blank=True)
    weight_kg = models.DecimalField(max_digits=15, decimal_places=4, null=True, blank=True)
    width_cm = models.DecimalField(max_digits=10, decimal_places=2, null=True, blank=True)
    height_cm = models.DecimalField(max_digits=10, decimal_places=2, null=True, blank=True)
    depth_cm = models.DecimalField(max_digits=10, decimal_places=2, null=True, blank=True)
    location = models.CharField(max_length=100, null=True, blank=True)
    ncm = models.CharField(max_length=8, null=True, blank=True)
    cest = models.CharField(max_length=7, null=True, blank=True)
    cfop_default = models.CharField(max_length=4, null=True, blank=True)
    origin = models.SmallIntegerField(default=0)
    cst_csosn = models.CharField(max_length=4, null=True, blank=True)
    service_code = models.CharField(max_length=10, null=True, blank=True)
    warranty_days = models.IntegerField(null=True, blank=True)
    allow_fraction = models.BooleanField(default=False)
    tags = ArrayField(models.TextField(), default=list, blank=True)
    active = models.BooleanField(default=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "sku"], name="uq_product_sku"),
            models.UniqueConstraint(fields=["tenant", "barcode"], name="uq_product_barcode"),
            models.CheckConstraint(condition=Q(kind__in=("product", "service")), name="ck_product_kind"),
            models.CheckConstraint(condition=Q(origin__gte=0, origin__lte=8), name="ck_product_origin"),
            models.CheckConstraint(
                condition=Q(warranty_days__isnull=True) | Q(warranty_days__gte=0), name="ck_product_warranty_days"
            ),
        ]
        indexes = [models.Index(fields=["tenant", "updated_at", "id"], name="ix_product_sync")]

    def __str__(self):
        return f"{self.sku} {self.name}"


class ProductImage(TenantModel):
    """An image of the gallery of a product; the main image is Product.image_path"""

    product = models.ForeignKey(Product, models.PROTECT, related_name="images")
    path = models.CharField(max_length=500, null=True, blank=True)
    alt_text = models.CharField(max_length=255, null=True, blank=True)
    sort_order = models.IntegerField(default=0)

    def __str__(self):
        return self.path or str(self.id)


class PaymentTerm(TenantModel):
    """30/60/90: installments [{days, percent}] whose percents add to 100"""

    name = models.CharField(max_length=255)
    installments = models.JSONField(default=list)
    active = models.BooleanField(default=True)

    def __str__(self):
        return self.name


class PaymentMethod(TenantModel):
    name = models.CharField(max_length=255)
    kind = models.CharField(max_length=30)
    financial_account = models.ForeignKey(
        "finance.FinancialAccount", models.PROTECT, null=True, blank=True, related_name="payment_methods"
    )
    fee_percent = models.DecimalField(max_digits=7, decimal_places=4, default=0)
    days_to_settle = models.IntegerField(default=0)
    max_installments = models.SmallIntegerField(default=1)
    generates_receivable = models.BooleanField(default=False)
    allows_change = models.BooleanField(default=False)
    available_in_pos = models.BooleanField(default=True)
    sort_order = models.IntegerField(default=0)
    active = models.BooleanField(default=True)

    def __str__(self):
        return self.name


class Partner(TenantModel):
    """A customer and/or supplier, person (CPF) or company (CNPJ)"""

    code = models.CharField(max_length=50, null=True, blank=True)
    person_type = models.CharField(max_length=20)
    document = models.CharField(max_length=14, null=True, blank=True)
    name = models.CharField(max_length=255)
    trade_name = models.CharField(max_length=255, null=True, blank=True)
    state_registration = models.CharField(max_length=30, null=True, blank=True)
    ie_indicator = models.CharField(max_length=20, default="non_contributor")
    municipal_registration = models.CharField(max_length=30, null=True, blank=True)
    birth_date = models.DateField(null=True, blank=True)
    email = models.CharField(max_length=255, null=True, blank=True)
    phone = models.CharField(max_length=20, null=True, blank=True)
    mobile = models.CharField(max_length=20, null=True, blank=True)
    whatsapp = models.CharField(max_length=20, null=True, blank=True)
    is_customer = models.BooleanField(default=True)
    is_supplier = models.BooleanField(default=False)
    credit_limit = money(2, default=0)
    default_payment_term = models.ForeignKey(
        PaymentTerm, models.PROTECT, null=True, blank=True, related_name="partners"
    )
    notes = models.CharField(max_length=5000, null=True, blank=True)
    tags = ArrayField(models.TextField(), default=list, blank=True)
    active = models.BooleanField(default=True)

    class Meta:
        constraints = [
            models.UniqueConstraint(fields=["tenant", "document"], name="uq_partner_document"),
            models.CheckConstraint(condition=Q(is_customer=True) | Q(is_supplier=True), name="ck_partner_role"),
            models.CheckConstraint(
                condition=Q(person_type__in=("individual", "company")), name="ck_partner_person_type"
            ),
        ]
        indexes = [models.Index(fields=["tenant", "updated_at", "id"], name="ix_partner_sync")]

    def __str__(self):
        return self.name


class PartnerAddress(TenantModel):
    partner = models.ForeignKey(Partner, models.CASCADE, related_name="addresses")
    kind = models.CharField(max_length=20, default="main")
    zip_code = models.CharField(max_length=8, null=True, blank=True)
    street = models.CharField(max_length=255)
    number = models.CharField(max_length=20, null=True, blank=True)
    complement = models.CharField(max_length=255, null=True, blank=True)
    district = models.CharField(max_length=255, null=True, blank=True)
    city = models.CharField(max_length=255)
    city_ibge_code = models.CharField(max_length=7, null=True, blank=True)
    state = models.CharField(max_length=2)
    country = models.CharField(max_length=2, default="BR")
    is_default = models.BooleanField(default=False)

    class Meta:
        verbose_name_plural = "partner addresses"

    def __str__(self):
        return f"{self.street}, {self.city}"


class PartnerContact(TenantModel):
    partner = models.ForeignKey(Partner, models.CASCADE, related_name="contacts")
    name = models.CharField(max_length=255)
    role = models.CharField(max_length=255, null=True, blank=True)
    email = models.CharField(max_length=255, null=True, blank=True)
    phone = models.CharField(max_length=20, null=True, blank=True)
    notes = models.CharField(max_length=5000, null=True, blank=True)

    def __str__(self):
        return self.name
