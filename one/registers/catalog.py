"""
Product categories in a tree of at most 3 levels with an image (docs/03 §5), and how sales are
paid: payment methods and payment terms (docs/03 §8). From the Go API's registers/catalog.go.
"""

import re
import unicodedata
from decimal import Decimal

from django.urls import path

from core import access, images, problems, resources
from core.hooks import NoHooks
from core.http import no_content, ok
from core.ids import path_id
from core.resources import View
from core.spec import (
    NOT_BLANK,
    NOT_EMPTY,
    NOT_NULL,
    Dec,
    F,
    Kind,
    Mode,
    Spec,
    Transform,
    check,
    decimal_max,
    decimal_min,
    digits,
    max_len,
    maximum,
    minimum,
    pattern,
)
from finance.models import FinancialAccount
from registers import models

MAX_DEPTH = 3


def slug_of(text: str) -> str:
    """'Peças e Acessórios' → 'pecas-e-acessorios'"""
    plain = "".join(c for c in unicodedata.normalize("NFKD", text.lower()) if not unicodedata.combining(c))
    return "-".join(part for part in re.split(r"[^a-z0-9]+", plain) if part)


def parent_of(tenant: str, id_):
    return models.ProductCategory.objects.of(tenant).filter(id=id_).values_list("parent_id", flat=True).first()


def subtree(tenant: str, id_) -> list:
    """The category and every one below it"""
    ids, level = [id_], [id_]
    while level and len(ids) < 10_000:
        level = list(models.ProductCategory.objects.of(tenant).filter(parent_id__in=level).values_list("id", flat=True))
        ids += level
    return ids


def height(tenant: str, id_) -> int:
    """The levels of the subtree of a category (1 = no children)"""
    levels, level = 1, [id_]
    while levels < 50:
        level = list(models.ProductCategory.objects.of(tenant).filter(parent_id__in=level).values_list("id", flat=True))
        if not level:
            break
        levels += 1
    return levels


class CategoryHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        if not record.get("slug"):
            record.set("slug", slug_of(record.get("name") or ""))
        parent = record.get("parentId")
        if parent is None:
            return
        if not models.ProductCategory.objects.of(tx.tenant).filter(id=parent).exists():
            raise problems.invalid("parentId", "Categoria pai não encontrada.")
        # The levels below the category count too when it moves
        below = height(tx.tenant, record.id) - 1 if record.id is not None and existing is not None else 0
        limit = max(MAX_DEPTH - below, 0)
        depth = 1
        each = parent
        while each is not None:
            if record.id is not None and each == record.id:
                raise problems.invalid("parentId", "A categoria não pode ficar abaixo dela mesma.")
            depth += 1
            if depth > limit:
                raise problems.invalid("parentId", f"Máximo de {limit} níveis.")
            each = parent_of(tx.tenant, each)

    def present(self, caller, record, view):
        key = record.get("imagePath")
        view["imageUrl"] = images.url(key)
        view["imageThumbUrl"] = images.thumbnail_url(key)


CATEGORY = Spec(
    entity="ProductCategory",
    model=models.ProductCategory,
    permission="categories",
    fields=[
        F("parentId", Kind.UUID, attr="parent_id"),
        F("name").with_(NOT_BLANK, max_len(255)),
        # From the name when not given: 'Peças e Acessórios' → 'pecas-e-acessorios'
        F("slug")
        .with_(max_len(255), pattern("[a-z0-9]+(-[a-z0-9]+)*", "Use letras minúsculas, números e hífens."))
        .as_(Transform.BLANK_NULL),
        F("description").with_(max_len(5000)),
        # Set by PUT/DELETE /{id}/image
        F("imagePath").in_(Mode.HIDDEN),
        F("sortOrder", Kind.INT).value(0),
        F("active", Kind.BOOL).value(True),
    ],
    search=["name", "slug"],
    hooks=CategoryHooks(),
)


def tree(nodes: list[tuple], parent=None) -> list[dict]:
    """The nodes (id, parent, data) as {data, children} under parent, in their order; an
    unknown parent makes a root"""
    known = {n[0] for n in nodes}
    out = []
    for id_, of, data in nodes:
        under = (parent is None and of not in known) or (parent is not None and of == parent)
        if under:
            out.append({"data": data, "children": tree(nodes, id_)})
    return out


class CategoryTree(View):
    """Every category, as a tree ordered by sortOrder and name"""

    def get(self, request):
        caller, tenant = access.start(request, CATEGORY.action("read"))
        rows = models.ProductCategory.objects.of(tenant).order_by("sort_order", "name", "id")
        records = [resources.from_instance(CATEGORY, row) for row in rows]
        views = resources.present_all(caller, records)
        return ok(tree([(r.id, r.get("parentId"), v) for r, v in zip(records, views, strict=True)]))


def image_view(spec: Spec, field: str, folder: str):
    """PUT and DELETE /{id}/image of a record with an image field"""

    class ImageView(View):
        def put(self, request, id):
            caller = access.authenticate(request)
            data = images.uploaded_file(request)
            id_ = path_id(id)
            caller.require(spec.action("update"))
            resources.replace_image(caller, spec, field, folder, id_, data)
            return ok(resources.answer(caller, spec, id_))

        def delete(self, request, id):
            caller = access.authenticate(request)
            id_ = path_id(id)
            caller.require(spec.action("update"))
            resources.replace_image(caller, spec, field, folder, id_, None)
            return no_content()

    ImageView.__name__ = f"ImageView_{spec.entity}"
    return ImageView.as_view()


class PaymentMethodHooks(NoHooks):
    def validate(self, tx, caller, record, existing):
        account = record.get("financialAccountId")
        if account is not None and not FinancialAccount.objects.of(tx.tenant).filter(id=account).exists():
            raise problems.invalid("financialAccountId", "Conta financeira não encontrada.")


PAYMENT_METHOD = Spec(
    entity="PaymentMethod",
    model=models.PaymentMethod,
    permission="payment_methods",
    fields=[
        F("name").with_(NOT_BLANK, max_len(255)),
        F("kind").with_(
            NOT_NULL,
            pattern("cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other"),
        ),
        # The account the money goes to
        F("financialAccountId", Kind.UUID, attr="financial_account_id"),
        # The fee of the card operator
        Dec("feePercent", 4).with_(decimal_min("0"), decimal_max("100"), digits(3, 4)).value("0"),
        # D+N
        F("daysToSettle", Kind.INT).with_(minimum(0), maximum(365)).value(0),
        F("maxInstallments", Kind.SMALLINT).with_(minimum(1), maximum(48)).value(1),
        # Store credit and bank slip: the sale leaves an open receivable
        F("generatesReceivable", Kind.BOOL).value(False),
        # Cash: the payment may be larger, with change
        F("allowsChange", Kind.BOOL).value(False),
        F("availableInPos", Kind.BOOL).value(True),
        F("sortOrder", Kind.INT).value(0),
        F("active", Kind.BOOL).value(True),
    ],
    search=["name"],
    hooks=PaymentMethodHooks(),
)


def plain(value: Decimal) -> str:
    """A decimal without its trailing zeros nor an exponent: 50.00 → 50"""
    text = format(value, "f")
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    return text or "0"


def _days(value):
    if isinstance(value, bool):
        return None
    if isinstance(value, int):
        return value
    if isinstance(value, str) and re.fullmatch(r"\s*[+-]?\d+\s*", value):
        return int(value)
    return None


def _percent(value):
    if isinstance(value, bool):
        return None
    if isinstance(value, int | Decimal):
        return Decimal(value)
    if isinstance(value, str):
        try:
            parsed = Decimal(value.strip())
        except ArithmeticError:
            return None
        return parsed if parsed.is_finite() else None
    return None


def installments(record) -> list[tuple]:
    """The installments as (days, percent), None for what is missing or of another type"""
    value = record.get("installments")
    out = []
    for item in value if isinstance(value, list) else []:
        item = item if isinstance(item, dict) else {}
        out.append((_days(item.get("days")), _percent(item.get("percent"))))
    return out


class PaymentTermHooks(NoHooks):
    def check(self, record, errs):
        """The rules of each installment, as Bean Validation checks the items of a list"""
        for i, (days, percent) in enumerate(installments(record)):
            check(errs, f"installments[{i}].days", days, [NOT_NULL, minimum(0), maximum(3650)])
            check(
                errs,
                f"installments[{i}].percent",
                percent,
                [NOT_NULL, decimal_min("0", False), decimal_max("100"), digits(3, 4)],
            )

    def validate(self, tx, caller, record, existing):
        """The percents add to exactly 100 and the days go up (docs/04 §8)"""
        rows = installments(record)
        total = sum((p for _, p in rows if p is not None), Decimal(0))
        if total != 100:
            raise problems.invalid("installments", f"A soma dos percentuais deve ser 100 (hoje {plain(total)}).")
        for i in range(1, len(rows)):
            before, now = rows[i - 1][0], rows[i][0]
            if now is None or (before is not None and now <= before):
                raise problems.invalid(f"installments[{i}].days", "Os prazos devem ser crescentes.")
        record.set(
            "installments",
            [{"days": d, "percent": plain(p) if p is not None else None} for d, p in rows],
        )


PAYMENT_TERM = Spec(
    entity="PaymentTerm",
    model=models.PaymentTerm,
    permission="payment_terms",
    fields=[
        # '30/60/90'
        F("name").with_(NOT_BLANK, max_len(255)),
        # [{days, percent}]: due days after the date, whose percents add to 100
        F("installments", Kind.JSON).with_(NOT_EMPTY, max_len(48)).or_empty(),
        F("active", Kind.BOOL).value(True),
    ],
    search=["name"],
    hooks=PaymentTermHooks(),
)


def urls() -> list:
    return [
        path("v1/product-categories/tree", CategoryTree.as_view()),
        path("v1/product-categories/<str:id>/image", image_view(CATEGORY, "imagePath", "categories")),
        *resources.routes("product-categories", CATEGORY),
        *resources.routes("payment-methods", PAYMENT_METHOD),
        *resources.routes("payment-terms", PAYMENT_TERM),
    ]
