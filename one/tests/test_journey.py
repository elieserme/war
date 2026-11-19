"""
The main journey of 09 §4, in order and in one test, ported from the Go API's journey_test.go:
signup, signin, products, purchases, cash, sales, the closing of the cash, the check of the stock,
revisions and trash, the isolation from a second company and the signout. The values are compared
as exact decimal strings.
"""

import copy
import io
import uuid
from decimal import Decimal

from django.db.models import Case, DecimalField, F, Sum, Value, When
from django.db.models.functions import Coalesce

from accounts.models import User
from core.models import AuditEntry
from registers.models import Product, Store
from stock.models import StockBalance, StockMovement
from tests.conftest import PASSWORD, all_of, at, cnpj, email, file_form, find, numeric_cnpj, s, session_of, signup_body
from tests.test_finance import day
from tests.test_reports import pdf, report
from tests.test_sales import method_id

BARCODE = "7891000315507"


def photo(width: int, height: int) -> bytes:
    """A PNG of the size without transparency (it becomes a JPEG)"""
    from PIL import Image

    image = Image.new("RGB", (width, height))
    image.putdata([(x % 256, y % 256, 120) for y in range(height) for x in range(width)])
    out = io.BytesIO()
    image.save(out, "PNG")
    return out.getvalue()


def stock_of(api, session, product: str):
    """The line of the warehouse in GET /products/{id}/stock"""
    return at(api.get(f"/v1/products/{product}/stock", session).expect(200), "[0]")


def money(value: Decimal) -> str:
    return str(value.quantize(Decimal("0.01")))


def test_the_main_journey(api, settings):
    settings.CORS_ALLOW_ALL_ORIGINS = False
    settings.CORS_ALLOWED_ORIGINS = []
    today = day(0)

    # Passo 0 — Saúde
    api.get("/health/live").expect(200)
    api.get("/health/ready").expect(200)
    doc = api.get("/openapi/v1.json").expect(200)
    assert at(doc, "paths./v1/products") is not None
    page = api.get("/docs")
    assert page.status == 200
    assert page.headers["Content-Type"].startswith("text/html")
    compressed = api.send("GET", "/openapi/v1.json", headers={"Accept-Encoding": "gzip"})
    assert compressed.headers.get("Content-Encoding") == "gzip"
    preflight = api.send(
        "OPTIONS",
        "/v1/products",
        headers={"Origin": "https://app.decisao.test", "Access-Control-Request-Method": "GET"},
    )
    assert not [h for h in preflight.headers if h.lower().startswith("access-control-")], preflight.headers

    # Passo 1 — Signup
    owner_email, company_id = email("owner"), cnpj()
    body = signup_body(owner_email, company_id, "Loja Jornada")
    auth = api.post("/v1/auth/signup", body).expect(201)
    assert isinstance(auth["accessToken"], str) and isinstance(auth["refreshToken"], str)
    assert s(auth, "company.cnpj") == company_id
    assert auth["roles"] == ["owner"]
    api.post("/v1/auth/signup", body).problem(409, "company_already_registered")
    api.post("/v1/auth/signup", signup_body(email("outra"), "11111111111111", "Inválida")).invalid("company.cnpj")
    o = session_of(auth, owner_email)
    stores = api.get("/v1/stores", o).expect(200)
    assert len(stores) == 1 and stores[0]["name"] == "MATRIZ"
    store_id = stores[0]["id"]
    warehouses = api.get("/v1/warehouses", o).expect(200)
    assert len(warehouses) == 1 and warehouses[0]["name"] == "Principal" and warehouses[0]["isDefault"] is True
    warehouse_id = warehouses[0]["id"]
    units = api.get("/v1/units?code=UN", o).expect(200)
    assert len(units) == 1
    unit_id = units[0]["id"]
    methods = api.get("/v1/payment-methods?size=50", o).expect(200)
    cash = find(methods, "kind", "cash")
    assert cash["name"] == "Dinheiro"
    pix = s(find(methods, "kind", "pix"), "id")
    term_id = s(find(api.get("/v1/payment-terms", o).expect(200), "name", "30 dias"), "id")
    cash_account = find(api.get("/v1/financial-accounts", o).expect(200), "name", "Caixa da loja")
    assert cash_account["kind"] == "cash"
    # UUIDv7 keys, global and of the company
    ids = [User.objects.get(email=owner_email).id, *Store.objects.of(o.company_id).values_list("id", flat=True)]
    assert all(uuid.UUID(str(i)).version == 7 for i in ids)

    # Passo 2 — Signin e sessão
    api.post("/v1/auth/signin", {"email": owner_email, "password": "Errada@2026"}).problem(401, "invalid_credentials")
    o = api.signin(owner_email, PASSWORD)
    me = api.get("/v1/auth/me", o).expect(200)
    assert "owner" in me["roles"]
    assert s(me, "company.cnpj") == company_id
    api.get("/v1/products").expect(401)
    rotated = s(api.post("/v1/auth/refresh", {"refreshToken": o.refresh}).expect(200), "refreshToken")
    assert rotated != o.refresh
    # The old token again: the family is revoked, the new one too
    api.post("/v1/auth/refresh", {"refreshToken": o.refresh}).expect(401)
    api.post("/v1/auth/refresh", {"refreshToken": rotated}).expect(401)
    o = api.signin(owner_email, PASSWORD)

    # Passo 3 — Cadastro de produtos
    category_id = api.create(o, "/v1/product-categories", {"name": "Acessórios"})
    data, kind = file_form(photo(800, 600), "c.png", "image/png")
    category = api.send(
        "PUT", f"/v1/product-categories/{category_id}/image", data=data, content_type=kind, token=o.access
    ).expect(200)
    image_url = s(category, "imageUrl").split("?")[0]
    assert f"{o.company_id}/categories/{category_id}/" in image_url and image_url.endswith(".jpg"), image_url
    api.create(o, "/v1/brands", {"name": "Genérica"})
    product_a = api.create(
        o,
        "/v1/products",
        {
            "sku": "CABO-001",
            "name": "Cabo USB-C",
            "barcode": BARCODE,
            "unitId": unit_id,
            "categoryId": category_id,
            "salePrice": "29.90",
            "controlsStock": True,
        },
    )
    product_b = api.create(
        o,
        "/v1/products",
        {
            "sku": "CARR-001",
            "name": "Carregador 20W",
            "unitId": unit_id,
            "categoryId": category_id,
            "salePrice": "89.90",
        },
    )
    service_c = api.create(
        o,
        "/v1/products",
        {
            "kind": "service",
            "sku": "SERV-001",
            "name": "Instalação",
            "unitId": unit_id,
            "salePrice": "50.00",
            "controlsStock": False,
        },
    )
    duplicate = api.post("/v1/products", {"sku": "CABO-001", "name": "Outro", "unitId": unit_id, "salePrice": "1"}, o)
    assert duplicate.status == 409 and duplicate.body == b""
    image = api.upload("PUT", f"/v1/products/{product_a}/image", o, "a.png").expect(200)
    assert isinstance(image["imageUrl"], str)
    assert s(api.get("/v1/products/lookup?code=" + BARCODE, o).expect(200), "id") == product_a
    contains = api.get("/v1/products?name:contains=cabo", o)
    assert all_of(contains.expect(200), "id") == [product_a]
    assert contains.headers["X-Total-Count"] == "1"
    # No balance yet: the line of the warehouse comes with the first movement
    assert api.get(f"/v1/products/{product_a}/stock", o).expect(200) == []

    # Passo 4 — Compra e entrada no estoque
    supplier_id = api.create(
        o,
        "/v1/partners",
        {
            "personType": "company",
            "document": numeric_cnpj(),
            "name": "Distribuidora Teste",
            "isCustomer": False,
            "isSupplier": True,
        },
    )

    def order(items, freight):
        body = {
            "supplierId": supplier_id,
            "storeId": store_id,
            "warehouseId": warehouse_id,
            "paymentTermId": term_id,
            "freightAmount": freight,
            "items": items,
        }
        return api.post("/v1/purchase-orders", body, o).expect(201)

    def receive(order_id):
        """send → receive → the invoice on the receipt → confirm"""
        assert s(api.action(f"/v1/purchase-orders/{order_id}/send", o).expect(200), "status") == "sent"
        receipt = api.action(f"/v1/purchase-orders/{order_id}/receive", o).expect(201)
        assert receipt["status"] == "draft"
        changed = copy.deepcopy(receipt)
        changed["invoiceNumber"], changed["invoiceDate"] = "1234", "2026-10-20"
        api.put(f"/v1/purchase-receipts/{receipt['id']}", changed, o).expect(204)
        assert s(api.action(f"/v1/purchase-receipts/{receipt['id']}/confirm", o).expect(200), "status") == "confirmed"
        return receipt["id"]

    order1 = order(
        [
            {"productId": product_a, "quantity": "10", "unitCost": "10.00"},
            {"productId": product_b, "quantity": "5", "unitCost": "40.00"},
        ],
        "10.00",
    )
    assert (order1["status"], order1["subtotal"], order1["total"], order1["code"]) == (
        "draft",
        "300.00",
        "310.00",
        "PC-000001",
    )
    receipt_id = receive(order1["id"])
    received = api.get(f"/v1/purchase-orders/{order1['id']}", o).expect(200)
    assert received["status"] == "received"
    assert all_of(received["items"], "receivedQuantity") == ["10.0000", "5.0000"]
    a = stock_of(api, o, product_a)
    assert (a["quantity"], a["averageCost"]) == ("10.0000", "10.3330")
    b = stock_of(api, o, product_b)
    assert (b["quantity"], b["averageCost"]) == ("5.0000", "41.3340")
    payables = api.get(
        f"/v1/financial-titles?kind=payable&sourceType=purchase_receipt&sourceId={receipt_id}", o
    ).expect(200)
    assert len(payables) == 1
    assert (payables[0]["totalAmount"], payables[0]["status"]) == ("310.00", "open")
    assert all_of(payables[0]["installments"], "dueDate") == ["2026-11-19"]
    receive(s(order([{"productId": product_a, "quantity": "10", "unitCost": "12.00"}], "0"), "id"))
    a = stock_of(api, o, product_a)
    assert (a["quantity"], a["averageCost"]) == ("20.0000", "11.1665")
    found = api.get(f"/v1/products/{product_a}", o).expect(200)
    assert (found["costPrice"], found["averageCost"]) == ("12.0000", "11.1665")

    # Passo 5 — Caixa
    def sale(items, payments):
        return {
            "channel": "pos",
            "storeId": store_id,
            "customerId": None,
            "complete": True,
            "items": items,
            "payments": payments,
        }

    sale1 = sale(
        [
            {"productId": product_a, "quantity": "3", "unitPrice": "29.90"},
            {"productId": product_b, "quantity": "1", "unitPrice": "89.90", "discountPercent": "5"},
        ],
        [
            {"paymentMethodId": pix, "amount": "100.00"},
            {"paymentMethodId": cash["id"], "amount": "75.10", "receivedAmount": "80.00"},
        ],
    )
    api.post("/v1/sales-orders", sale1, o).problem(409, "cash_session_required")
    opened = api.post(
        "/v1/cash-sessions/open",
        {"storeId": store_id, "financialAccountId": cash_account["id"], "openingAmount": "100.00"},
        o,
    ).expect(201)
    assert opened["status"] == "open"
    session_id = opened["id"]
    assert s(api.get("/v1/cash-sessions/current?storeId=" + store_id, o).expect(200), "id") == session_id

    # Passo 6 — Venda (PDV)
    # The payments add up to 170.00, not 175.10: refused, and the stock stays
    wrong = copy.deepcopy(sale1)
    wrong["payments"][1]["amount"] = "70.00"
    api.post("/v1/sales-orders", wrong, o).invalid("payments")
    assert stock_of(api, o, product_a)["quantity"] == "20.0000"
    created = api.post("/v1/sales-orders", sale1, o).expect(201)
    sale1_id = created["id"]
    assert (created["status"], created["subtotal"], created["discountAmount"], created["total"]) == (
        "completed",
        "179.60",
        "4.50",
        "175.10",
    )
    assert (created["changeAmount"], created["totalCost"], created["code"]) == ("4.90", "74.83", "PV-000001")
    line_a, line_b = find(created["items"], "productId", product_a), find(created["items"], "productId", product_b)
    assert (line_a["total"], line_a["unitCost"]) == ("89.70", "11.1665")
    assert (line_b["total"], line_b["unitCost"]) == ("85.40", "41.3340")
    a = stock_of(api, o, product_a)
    assert (a["quantity"], a["averageCost"]) == ("17.0000", "11.1665")
    assert stock_of(api, o, product_b)["quantity"] == "4.0000"
    receivables = api.get(f"/v1/financial-titles?kind=receivable&sourceType=sales_order&sourceId={sale1_id}", o).expect(
        200
    )
    assert {t["status"] for t in receivables} == {"paid"}
    assert money(sum(Decimal(t["totalAmount"]) for t in receivables)) == "175.10"
    movements_before = len(api.get("/v1/stock/movements?productId=" + product_a, o).expect(200))
    short = api.post(
        "/v1/sales-orders",
        sale([{"productId": product_a, "quantity": "18"}], [{"paymentMethodId": pix, "amount": "538.20"}]),
        o,
    ).problem(409, "insufficient_stock")
    assert "17" in str(short)
    assert stock_of(api, o, product_a)["quantity"] == "17.0000"
    assert len(api.get("/v1/stock/movements?productId=" + product_a, o).expect(200)) == movements_before
    quote = api.post(
        "/v1/sales-orders",
        {
            "storeId": store_id,
            "status": "quote",
            "items": [{"productId": product_b, "quantity": "2", "unitPrice": "89.90"}],
        },
        o,
    ).expect(201)
    assert (quote["status"], quote["code"]) == ("quote", "PV-000002")
    assert s(api.action(f"/v1/sales-orders/{quote['id']}/confirm", o).expect(200), "status") == "confirmed"
    b = stock_of(api, o, product_b)
    assert (b["quantity"], b["reserved"], b["available"]) == ("4.0000", "2.0000", "2.0000")
    api.post(
        "/v1/sales-orders",
        sale([{"productId": product_b, "quantity": "3"}], [{"paymentMethodId": pix, "amount": "269.70"}]),
        o,
    ).problem(409, "insufficient_stock")
    api.post(f"/v1/sales-orders/{quote['id']}/cancel", {"reason": "Cliente desistiu"}, o).expect(200)
    b = stock_of(api, o, product_b)
    assert (b["reserved"], b["available"]) == ("0.0000", "4.0000")
    sale2 = api.post(
        "/v1/sales-orders",
        sale(
            [{"productId": product_a, "quantity": "1", "unitPrice": "29.90"}],
            [{"paymentMethodId": cash["id"], "amount": "29.90"}],
        ),
        o,
    ).expect(201)
    assert stock_of(api, o, product_a)["quantity"] == "16.0000"
    cancelled = api.post(f"/v1/sales-orders/{sale2['id']}/cancel", {"reason": "Erro de digitação"}, o).expect(200)
    assert cancelled["status"] == "cancelled"
    assert stock_of(api, o, product_a)["quantity"] == "17.0000"
    titles = api.get(f"/v1/financial-titles?sourceType=sales_order&sourceId={sale2['id']}", o).expect(200)
    assert all_of(titles, "status") == ["cancelled"]
    transactions = api.get("/v1/financial-transactions?accountId=" + cash_account["id"], o).expect(200)
    assert "reversal" in all_of(transactions, "kind")

    # Passo 7 — Fechamento de caixa
    summary = api.get(f"/v1/cash-sessions/{session_id}/summary", o).expect(200)
    assert summary["cashSales"] == "75.10"
    assert find(summary["methods"], "kind", "pix")["amount"] == "100.00"
    assert summary["expected"] == "175.10"
    closed = api.post(f"/v1/cash-sessions/{session_id}/close", {"closingAmountDeclared": "175.10"}, o).expect(200)
    assert (closed["status"], closed["difference"]) == ("closed", "0.00")

    # Passo 8 — Conferência do estoque
    balances = api.get(f"/v1/stock/balances?warehouseId={warehouse_id}&nonZero=true&sort=sku", o).expect(200)
    assert all_of(balances, "productId") == [product_a, product_b]
    assert all_of(balances, "quantity") == ["17.0000", "4.0000"]

    def movements(product):
        rows = api.get(f"/v1/products/{product}/movements?size=50", o).expect(200)
        return [f"{m['reason']} {m['direction']} {m['quantity']} → {m['balanceAfter']}" for m in reversed(rows)]

    assert movements(product_a) == [
        "purchase in 10.0000 → 10.0000",
        "purchase in 10.0000 → 20.0000",
        "sale out 3.0000 → 17.0000",
        "sale out 1.0000 → 16.0000",
        "sale_return in 1.0000 → 17.0000",
    ]
    assert movements(product_b) == ["purchase in 5.0000 → 5.0000", "sale out 1.0000 → 4.0000"]
    valuation = report(api, o, "/v1/reports/stock-valuation?warehouseId=" + warehouse_id)
    assert find(valuation["rows"], "sku", "CABO-001")["total"] == "189.83"
    assert find(valuation["rows"], "sku", "CARR-001")["total"] == "165.34"
    assert s(valuation, "totals.total") == "355.17"
    disposition = api.get(f"/v1/reports/stock-valuation?warehouseId={warehouse_id}&format=pdf", o).headers[
        "Content-Disposition"
    ]
    assert disposition.startswith('attachment; filename="valorizacao-do-estoque-') and disposition.endswith('.pdf"')
    text = pdf(api, o, f"/v1/reports/stock-valuation?warehouseId={warehouse_id}&format=pdf")
    for part in ("Loja Jornada", "R$ 189,83", "R$ 165,34", "R$ 355,17"):
        assert part in text, part
    period = f"dateFrom={today}&dateTo={today}"
    abc = report(api, o, "/v1/reports/abc-curve?criterion=revenue&" + period)
    assert all_of(abc["rows"], "sku") == ["CABO-001", "CARR-001"]
    assert all_of(abc["rows"], "revenue") == ["89.70", "85.40"]
    assert all_of(abc["rows"], "percent") == ["51.23", "48.77"]
    assert all_of(abc["rows"], "cumulative") == ["51.23", "100.00"]
    assert all_of(abc["rows"], "abcClass") == ["A", "C"]
    text = pdf(api, o, "/v1/reports/abc-curve?format=pdf&criterion=revenue&" + period)
    for part in ("Curva ABC", "51,23%", "100,00%"):
        assert part in text, part
    text = pdf(api, o, "/v1/reports/price-list?format=pdf")
    assert "CABO-001" in text and "R$ 29,90" in text
    assert "Custo" not in text
    api.get("/v1/reports/sales?dateFrom=2026-01-01&dateTo=2027-06-30", o).invalid("dateTo")
    assert report(api, o, "/v1/reports/low-stock")["rows"] == []
    full = api.get(f"/v1/products/{product_a}", o).expect(200)
    full["minStock"] = "20"
    api.put(f"/v1/products/{product_a}", full, o).expect(204)
    assert all_of(report(api, o, "/v1/reports/low-stock")["rows"], "sku") == ["CABO-001"]
    # Every balance is the sum of its movements
    signed = Case(When(direction="in", then=F("quantity")), default=-F("quantity"), output_field=DecimalField())
    for balance in StockBalance.objects.filter(tenant_id=o.company_id):
        moved = StockMovement.objects.filter(
            tenant_id=o.company_id, product_id=balance.product_id, warehouse_id=balance.warehouse_id
        ).aggregate(total=Coalesce(Sum(signed), Value(Decimal(0))))["total"]
        assert balance.quantity == moved
    open_titles = api.get("/v1/financial-titles?kind=payable&status=open", o).expect(200)
    assert money(sum(Decimal(t["totalAmount"]) for t in open_titles)) == "430.00"

    # Passo 9 — Revisões, exclusão e restauração
    full = api.get(f"/v1/products/{product_a}", o).expect(200)
    full["salePrice"] = "31.90"
    api.put(f"/v1/products/{product_a}", full, o).expect(204)
    revisions = api.get(f"/v1/products/{product_a}/revisions", o).expect(200)
    first, last = revisions[0], revisions[-1]
    assert (first["type"], s(first, "data.salePrice"), first["userId"]) == ("create", "29.90", o.user_id)
    assert (last["type"], s(last, "data.salePrice"), last["userId"]) == ("update", "31.90", o.user_id)
    # The balance refers to A: a conflict of the database, without a body
    in_use = api.delete(f"/v1/products/{product_a}", o)
    assert in_use.status == 409 and in_use.body == b""
    api.delete(f"/v1/products/{service_c}", o).expect(204)
    assert service_c not in all_of(api.get("/v1/products?size=50", o).expect(200), "id")
    trashed = find(api.get("/v1/products/trash", o).expect(200), "data.id", service_c)
    assert (trashed["type"], trashed["userId"], s(trashed, "data.sku")) == ("delete", o.user_id, "SERV-001")
    entry = (
        AuditEntry.objects.filter(tenant_id=o.company_id, entity="Product", object_id=service_c)
        .select_related("revision")
        .order_by("-revision_id")
        .first()
    )
    assert (entry.rev_type, entry.data["sku"], str(entry.revision.user_id)) == (2, "SERV-001", o.user_id)
    new_c = api.create(
        o,
        "/v1/products",
        {"kind": "service", "sku": "SERV-001", "name": "Instalação nova", "unitId": unit_id, "salePrice": "60.00"},
    )
    # The SKU is taken by the new product: a conflict without a body
    taken = api.action(f"/v1/products/{service_c}/restore", o)
    assert taken.status == 409 and taken.body == b""
    api.delete(f"/v1/products/{new_c}", o).expect(204)
    assert s(api.action(f"/v1/products/{service_c}/restore", o).expect(200), "id") == service_c
    types = all_of(api.get(f"/v1/products/{service_c}/revisions", o).expect(200), "type")
    assert types[-2:] == ["delete", "create"]
    assert service_c not in all_of(api.get("/v1/products/trash", o).expect(200), "data.id")

    # Passo 10 — Isolamento entre tenants
    other = api.signup("Loja Outra")
    assert api.get("/v1/products/count", other).text() == "0"
    listing = api.get("/v1/products", other)
    assert listing.expect(200) == []
    assert listing.headers["X-Total-Count"] == "0"
    api.get(f"/v1/products/{product_a}", other).expect(404)
    api.get(f"/v1/products/{product_a}/stock", other).expect(404)
    api.get(f"/v1/sales-orders/{sale1_id}", other).expect(404)
    api.delete(f"/v1/products/{product_a}", other).expect(404)
    before = api.get(f"/v1/products/{product_a}", o).expect(200)
    intruder = {"sku": "INTRUSO", "name": "Intruso", "unitId": api.unit_id(other, "UN"), "salePrice": "1"}
    # The ids are global keys here: B's PUT on an id of A is a conflict (the Go API answers 201 with
    # a product of B under the same id; an accepted deviation, test_company), so B makes its own
    api.put(f"/v1/products/{product_a}", intruder, other).expect(409)
    intruder_id = api.create(other, "/v1/products", intruder)
    assert api.get(f"/v1/products/{product_a}", o).expect(200) == before
    other_store, other_pix = api.store(other), method_id(api, other, "pix")
    api.post(
        "/v1/sales-orders",
        {
            "storeId": other_store,
            "complete": True,
            "items": [{"productId": product_b, "quantity": "1"}],
            "payments": [{"paymentMethodId": other_pix, "amount": "89.90"}],
        },
        other,
    ).invalid("items[0].productId")
    api.get("/v1/products/lookup?code=" + BARCODE, other).expect(404)
    assert api.get("/v1/products/trash", other).expect(200) == []
    api.get(f"/v1/products/{service_c}/revisions", other).expect(404)
    api.action(f"/v1/products/{service_c}/restore", other).expect(404)
    values = {"dateFrom": today, "dateTo": today, "kind": "receivable", "month": today[:7]}
    for entry in report(api, other, "/v1/reports"):
        id_ = entry["id"]
        if id_ in ("cash-session", "inventory-count-sheet"):
            continue
        query = "".join(
            f"&{p['name']}={values[p['name']]}"
            for p in entry["params"]
            if p["name"] in values and (p.get("required") is True or id_ == "dre")
        )
        answer = api.get(f"/v1/reports/{id_}?format=json{query}", other)
        assert answer.status == 200, (id_, answer.text())
        assert "CABO-001" not in answer.text() and "CARR-001" not in answer.text(), id_
    api.get(f"/v1/reports/cash-session?sessionId={session_id}", other).expect(404)
    assert s(api.get("/v1/products/lookup?code=INTRUSO", other).expect(200), "id") == intruder_id
    warehouse_b = s(api.get("/v1/warehouses?isDefault=true", other).expect(200), "[0].id")
    api.post(
        "/v1/stock/adjustments",
        {
            "warehouseId": warehouse_b,
            "reason": "initial",
            "items": [{"productId": intruder_id, "quantity": "1", "unitCost": "1"}],
        },
        other,
    ).expect(201)
    first_other = api.post(
        "/v1/sales-orders",
        {
            "storeId": other_store,
            "complete": True,
            "items": [{"productId": intruder_id, "quantity": "1"}],
            "payments": [{"paymentMethodId": other_pix, "amount": "1.00"}],
        },
        other,
    ).expect(201)
    assert first_other["code"] == "PV-000001"
    assert Product.objects.filter(tenant_id=o.company_id, id__in=[product_a, product_b]).count() == 2
    assert Product.objects.filter(tenant_id=other.company_id, id__in=[product_a, product_b]).count() == 0

    # Passo 11 — Signout
    api.post("/v1/auth/signout", {"refreshToken": o.refresh}, o).expect(204)
    api.post("/v1/auth/refresh", {"refreshToken": o.refresh}).expect(401)
