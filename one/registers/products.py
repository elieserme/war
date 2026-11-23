"""
Products and services of the catalog (docs/03 §5), with their main image and a gallery.
costPrice and averageCost are answered only with products.view_cost; averageCost is kept by the
stock. From the Go API's registers/products.go.
"""

from decimal import ROUND_HALF_UP, Decimal

from django.db.models import F as Col
from django.urls import path

from core import access, images, problems, resources, service_codes
from core.audit import Tx
from core.hooks import NoHooks
from core.http import body_of, created, no_content, ok, origin_of, required, uuid_param
from core.ids import new_id, parse_uuid, path_id
from core.resources import View
from core.spec import (
    NOT_BLANK,
    NOT_NULL,
    Dec,
    Errors,
    F,
    Kind,
    Mode,
    Spec,
    Transform,
    check,
    decimal_min,
    digits,
    elements,
    max_len,
    maximum,
    minimum,
    pattern,
)
from core.text import is_valid_gtin
from registers import models
from registers.catalog import image_view, subtree

VIEW_COST = "products.view_cost"

COST = (decimal_min("0"), digits(11, 4))
PRICE = (decimal_min("0"), digits(13, 2))
SIZE = (decimal_min("0"), digits(8, 2))


def low_stock(queryset, tenant: str, store):
    """The products that control stock and have less than their minimum (in the warehouses of
    the store, when given)"""
    from django.db.models import DecimalField, OuterRef, Subquery, Sum, Value
    from django.db.models.functions import Coalesce

    from stock.models import StockBalance

    balances = StockBalance.objects.of(tenant).filter(product_id=OuterRef("pk"))
    if store is not None:
        balances = balances.filter(warehouse__store_id=store)
    total = balances.values("product_id").annotate(total=Sum("quantity")).values("total")
    zero = Value(0, output_field=DecimalField(max_digits=15, decimal_places=4))
    return (
        queryset.filter(controls_stock=True)
        .annotate(stock_total=Coalesce(Subquery(total), zero))
        .filter(stock_total__lt=Col("min_stock"))
    )


class ProductHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        barcode = record.get("barcode")
        if barcode and not is_valid_gtin(barcode):
            raise problems.invalid("barcode", "Código de barras (GTIN) inválido.")
        if not models.Unit.objects.of(tx.tenant).filter(id=record.get("unitId")).exists():
            raise problems.invalid("unitId", "Unidade não encontrada.")
        category = record.get("categoryId")
        if category is not None and not models.ProductCategory.objects.of(tx.tenant).filter(id=category).exists():
            raise problems.invalid("categoryId", "Categoria não encontrada.")
        brand = record.get("brandId")
        if brand is not None and not models.Brand.objects.of(tx.tenant).filter(id=brand).exists():
            raise problems.invalid("brandId", "Marca não encontrada.")
        starts, ends = record.get("promoStartsAt"), record.get("promoEndsAt")
        if starts is not None and ends is not None and ends <= starts:
            raise problems.invalid("promoEndsAt", "O fim da promoção deve ser depois do início.")
        low, high = record.get("minStock"), record.get("maxStock")
        if low is not None and high is not None and high < low:
            raise problems.invalid("maxStock", "O estoque máximo deve ser maior que o mínimo.")
        if record.get("kind") == "service":
            record.set("controlsStock", False)
        code = record.get("serviceCode")
        if code:
            found = service_codes.find(code)
            if found is None:
                raise problems.invalid(
                    "serviceCode", "Código de serviço fora da lista nacional da NFS-e (6 dígitos, como 14.01.01)."
                )
            record.set("serviceCode", found["code"])

        # Kept by the stock and by their own endpoints; the cost only with products.view_cost
        def stored(name):
            return Decimal(0) if existing is None else existing.get(name)

        record.set("averageCost", stored("averageCost"))
        if existing is not None:
            record.set("imagePath", existing.get("imagePath"))
        if not caller.can(VIEW_COST) or record.get("costPrice") is None:
            record.set("costPrice", stored("costPrice"))

    def before_delete(self, tx, record):
        """The gallery goes with the product; its files stay for a restore (docs/02 §9.5)"""
        for id_ in models.ProductImage.objects.of(tx.tenant).filter(product_id=record.id).values_list("id", flat=True):
            image = resources.find(IMAGE, tx.tenant, id_, lock=True)
            if image is not None:
                resources.delete(tx, image)

    def present(self, caller, record, view):
        if not caller.can(VIEW_COST):
            view["costPrice"] = None
            view["averageCost"] = None
        key = record.get("imagePath")
        view["imageUrl"] = images.url(key)
        view["imageThumbUrl"] = images.thumbnail_url(key)

    def filter(self, origin, queryset, tenant):
        """categoryId takes the subcategories; lowStock compares the stock to minStock"""
        category = uuid_param(origin, "categoryId")
        if category is not None:
            queryset = queryset.filter(category_id__in=subtree(tenant, category))
        if (origin.param("lowStock") or "").lower() == "true":
            store = uuid_param(origin, "storeId")
            queryset = low_stock(queryset, tenant, store)
        return queryset


PRODUCT = Spec(
    entity="Product",
    model=models.Product,
    permission="products",
    fields=[
        F("kind").with_(NOT_NULL, pattern("product|service")).or_("product"),
        # The internal code, kept in upper case
        F("sku").with_(NOT_BLANK, max_len(60)).as_(Transform.TRIM_UPPER),
        # GTIN/EAN with 8, 12, 13 or 14 digits
        F("barcode").as_(Transform.BLANK_NULL),
        F("name").with_(NOT_BLANK, max_len(255)),
        F("description").with_(max_len(5000)),
        F("categoryId", Kind.UUID, attr="category_id"),
        F("brandId", Kind.UUID, attr="brand_id"),
        F("unitId", Kind.UUID, attr="unit_id").with_(NOT_NULL),
        # Set by PUT/DELETE /{id}/image
        F("imagePath").in_(Mode.HIDDEN),
        # The last purchase cost; null in the answer without products.view_cost
        Dec("costPrice", 4).with_(*COST).or_("0"),
        # Kept by the stock
        Dec("averageCost", 4).in_(Mode.READ_ONLY).or_("0"),
        Dec("salePrice", 2).with_(*PRICE).value("0"),
        Dec("promoPrice", 2).with_(*PRICE),
        F("promoStartsAt", Kind.INSTANT),
        F("promoEndsAt", Kind.INSTANT),
        Dec("markupPercent", 4).with_(digits(3, 4)),
        # Services never control stock
        F("controlsStock", Kind.BOOL).value(True),
        Dec("minStock", 4).with_(*COST).value("0"),
        Dec("maxStock", 4).with_(*COST),
        Dec("weightKg", 4).with_(*COST),
        Dec("widthCm", 2).with_(*SIZE),
        Dec("heightCm", 2).with_(*SIZE),
        Dec("depthCm", 2).with_(*SIZE),
        # The shelf or aisle
        F("location").with_(max_len(100)),
        # Tax data, for NF-e/NFC-e/NFS-e later
        F("ncm").with_(pattern("[0-9]{8}")),
        F("cest").with_(pattern("[0-9]{7}")),
        F("cfopDefault").with_(pattern("[0-9]{4}")),
        F("origin", Kind.SMALLINT).with_(minimum(0), maximum(8)).value(0),
        F("cstCsosn").with_(max_len(4)),
        # The LC 116 code of a service
        F("serviceCode").with_(max_len(10)),
        F("warrantyDays", Kind.INT).with_(minimum(0)),
        F("allowFraction", Kind.BOOL).value(False),
        F("tags", Kind.TEXT_LIST).with_(elements(True, 50)).or_empty(),
        F("active", Kind.BOOL).value(True),
    ],
    search=["name", "sku", "barcode"],
    # categoryId includes the subcategories
    extra=["categoryId", "lowStock", "storeId"],
    hooks=ProductHooks(),
)


class ImageHooks(NoHooks):
    def present(self, caller, record, view):
        key = record.get("path")
        view["url"] = images.url(key)
        view["thumbUrl"] = images.thumbnail_url(key)


IMAGE = Spec(
    entity="ProductImage",
    model=models.ProductImage,
    permission="products",
    fields=[
        F("productId", Kind.UUID, attr="product_id").in_(Mode.READ_ONLY),
        F("path").in_(Mode.HIDDEN),
        F("altText").with_(max_len(255)),
        F("sortOrder", Kind.INT).value(0),
    ],
    hooks=ImageHooks(),
)


def require_product(tenant: str, id_) -> None:
    if not resources.exists(PRODUCT, tenant, id_):
        raise problems.not_found()


def gallery_of(caller, tenant: str, id_) -> list[dict]:
    rows = models.ProductImage.objects.of(tenant).filter(product_id=id_).order_by("sort_order", "id")
    return resources.present_all(caller, [resources.from_instance(IMAGE, row) for row in rows])


class Lookup(View):
    """The product of a barcode or SKU (the POS and the scanner)"""

    def get(self, request):
        caller, tenant = access.start(request, PRODUCT.action("read"))
        code = (origin_of(request).param("code") or "").strip()
        if not code:
            raise problems.invalid("code", "Informe o código de barras ou o SKU.")
        from django.db.models import Q

        instance = (
            models.Product.objects.of(tenant)
            .filter(Q(barcode=code) | Q(sku=code.upper()))
            .order_by(Col("barcode").asc(nulls_last=True))
            .first()
        )
        if instance is None:
            raise problems.not_found()
        return ok(resources.present(caller, resources.from_instance(PRODUCT, instance)))


class Gallery(View):
    def get(self, request, id):
        caller, tenant, id_ = access.start_with_id(request, PRODUCT.action("read"), id)
        require_product(tenant, id_)
        return ok(gallery_of(caller, tenant, id_))

    def post(self, request, id):
        """Adds the image of the file field to the end of the gallery"""
        caller = access.authenticate(request)
        data, fields = images.upload_parts(request)
        id_ = path_id(id)
        tenant = caller.allow(PRODUCT.action("update"))
        require_product(tenant, id_)
        alt_text = (fields.get("altText") or "").strip() or None
        errs = Errors()
        check(errs, "altText", alt_text, [max_len(255)])
        errs.check()
        image_id = new_id()

        def swap(key):
            with Tx(tenant, caller.user_id) as tx:
                last = (
                    models.ProductImage.objects.of(tenant)
                    .filter(product_id=id_)
                    .order_by("-sort_order")
                    .values_list("sort_order", flat=True)
                    .first()
                )
                image = IMAGE.empty()
                image.id = image_id
                image.set("productId", id_)
                image.set("path", key)
                image.set("altText", alt_text)
                image.set("sortOrder", 0 if last is None else last + 1)
                resources.insert(tx, image)
            return None

        images.replace(f"{tenant}/products/{id_}/gallery", data, swap)
        view = resources.answer(caller, IMAGE, image_id)
        return created(view, origin_of(request).url.rstrip("/") + "/" + str(image_id))


class GalleryImage(View):
    def delete(self, request, id, image_id):
        caller = access.authenticate(request)
        id_, image_id_ = path_id(id), path_id(image_id)
        caller.require(PRODUCT.action("update"))
        tenant = caller.company()

        def swap(_):
            with Tx(tenant, caller.user_id) as tx:
                image = resources.find(IMAGE, tenant, image_id_, lock=True)
                if image is None or image.get("productId") != id_:
                    raise problems.not_found()
                resources.delete(tx, image)
            return image.get("path")

        images.replace("", None, swap)
        return no_content()


class GalleryOrder(View):
    def put(self, request, id):
        """Orders the gallery by the given image ids (all of them)"""
        caller = access.authenticate(request)
        id_ = path_id(id)
        body = body_of(request)
        if body is None:
            raise problems.invalid("order", "não deve ser nulo")
        if not isinstance(body, dict):
            raise problems.bad_request("JSON inválido: o corpo deve ser um objeto.")
        from accounts.users import uuid_list

        wanted = uuid_list(body, "imageIds")
        if wanted is None:
            raise problems.invalid("imageIds", "não deve ser nulo")
        tenant = caller.allow(PRODUCT.action("update"))
        # The product of another company, or none, is a 404 as in the other routes of the gallery
        require_product(tenant, id_)
        with Tx(tenant, caller.user_id) as tx:
            rows = models.ProductImage.objects.of(tenant).filter(product_id=id_).select_for_update().order_by("id")
            gallery = [resources.from_instance(IMAGE, row) for row in rows]
            if sorted(str(i.id) for i in gallery) != sorted(str(i) for i in wanted):
                raise problems.invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada.")
            for image in gallery:
                changed = image.clone()
                changed.set("sortOrder", wanted.index(image.id))
                resources.write(tx, image, changed)
        return ok(gallery_of(caller, tenant, id_))


class BulkPrice(View):
    """The sale price of the given products or of a category (with its subcategories): percent is
    price × (1 + value/100), fixed is price + value (value may be negative)"""

    def post(self, request):
        caller = access.authenticate(request)
        body = required(body_of(request))
        from accounts.users import uuid_list

        product_ids = uuid_list(body, "productIds")
        category = body.get("categoryId")
        if category is not None:
            category = parse_uuid(category) if isinstance(category, str) else None
            if category is None:
                raise problems.bad_request("JSON inválido: o valor de 'categoryId' deve ser um UUID.")
        mode = body.get("mode")
        if mode is not None and not isinstance(mode, str):
            raise problems.bad_request("JSON inválido: o valor de 'mode' deve ser um texto.")
        value = body.get("value")
        if value is not None:
            from core.spec import read_kind

            value, valid = read_kind(Kind.DECIMAL, value)
            if not valid:
                raise problems.bad_request("JSON inválido: o valor de 'value' deve ser um número.")
        errs = Errors()
        check(errs, "mode", mode, [NOT_NULL, pattern("percent|fixed")])
        if value is None:
            errs.add("value", "não deve ser nulo")
        errs.check()
        caller.require(PRODUCT.action("update"))
        by_ids = bool(product_ids)
        if by_ids == (category is not None):
            raise problems.invalid("productIds", "Informe productIds ou categoryId.")
        tenant = caller.company()
        with Tx(tenant, caller.user_id) as tx:
            query = models.Product.objects.of(tenant)
            if by_ids:
                query = query.filter(id__in=product_ids)
            else:
                query = query.filter(category_id__in=subtree(tenant, category))
            rows = list(query.select_for_update().order_by("sku"))
            records = [resources.from_instance(PRODUCT, row) for row in rows]
            for product in records:
                price = product.get("salePrice") or Decimal(0)
                after = price * (1 + value / 100) if mode == "percent" else price + value
                if after < 0:
                    raise problems.invalid("value", f"O preço de {product.get('sku')} ficaria negativo.")
                changed = product.clone()
                # Half away from zero
                changed.set("salePrice", after.quantize(Decimal("0.01"), rounding=ROUND_HALF_UP))
                resources.write(tx, product, changed)
        return ok({"updated": len(records)})


def urls() -> list:
    base = "v1/products"
    return [
        path(f"{base}/lookup", Lookup.as_view()),
        path(f"{base}/bulk-price", BulkPrice.as_view()),
        path(f"{base}/<str:id>/image", image_view(PRODUCT, "imagePath", "products")),
        path(f"{base}/<str:id>/images", Gallery.as_view()),
        path(f"{base}/<str:id>/images/order", GalleryOrder.as_view()),
        path(f"{base}/<str:id>/images/<str:image_id>", GalleryImage.as_view()),
        *resources.routes("products", PRODUCT),
    ]
