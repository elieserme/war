"""Reports in JSON, CSV and PDF from the same query (docs/04 §12.2, docs/02 §17), and the dashboard,
from e2e/reports_test.go"""

import base64
import re
import zlib
from urllib.parse import quote

from core.text import sao_paulo_today
from tests.conftest import all_of, at, find, s
from tests.test_sales import method_id, open_cash
from tests.test_stock import default_warehouse

STRING = re.compile(rb"\(((?:\\.|[^\\)])*)\)\s*Tj")


def unescape(raw: bytes) -> str:
    """The bytes of a PDF string (its escapes decoded), in WinAnsi"""
    out = bytearray()
    k = 0
    while k < len(raw):
        b = raw[k]
        if b == 0x5C and k + 1 < len(raw):
            k += 1
            if raw[k : k + 3].isdigit() and len(raw[k : k + 3]) == 3:
                out.append(int(raw[k : k + 3], 8))
                k += 3
                continue
            b = {ord("n"): 10, ord("r"): 13, ord("t"): 9}.get(raw[k], raw[k])
        out.append(b)
        k += 1
    return out.decode("cp1252", errors="replace")


def pdf_text(data: bytes) -> str:
    """The texts the content streams draw, one per line"""
    texts = []
    for match in re.finditer(rb"stream\r?\n", data):
        start = match.end()
        end = data.find(b"endstream", start)
        head = data[max(0, match.start() - 300) : match.start()]
        head = head[head.rfind(b"<<") :]
        body = data[start:end].strip()
        if b"/Subtype /Image" in head or b"/Type /XObject" in head:
            continue
        try:
            if b"ASCII85Decode" in head:
                body = base64.a85decode(body.removesuffix(b"~>"))
            if b"FlateDecode" in head:
                body = zlib.decompress(body)
        except ValueError, zlib.error:
            continue
        texts += [unescape(m.group(1)) for m in STRING.finditer(body)]
    return "\n".join(texts)


def pdf(api, session, path: str) -> str:
    reply = api.get(path, session)
    assert reply.status == 200, reply.text()
    assert reply.headers["Content-Type"] == "application/pdf"
    assert reply.headers["Cache-Control"] == "no-store"
    assert reply.body.startswith(b"%PDF-")
    return pdf_text(reply.body)


def report(api, session, path: str):
    return api.get(path, session).expect(200)


def report_stocked(api, owner, sku: str, price: str) -> str:
    """A product with 10 in the default warehouse at cost 4, minimum 20"""
    body = {
        "sku": sku,
        "name": "Produto " + sku,
        "unitId": api.unit_id(owner, "UN"),
        "salePrice": price,
        "minStock": "20",
    }
    id_ = api.create(owner, "/v1/products", body)
    adjustment = {
        "warehouseId": default_warehouse(api, owner),
        "reason": "initial",
        "items": [{"productId": id_, "quantity": "10", "unitCost": "4"}],
    }
    api.post("/v1/stock/adjustments", adjustment, owner).expect(201)
    return id_


def sold(api, session, product: str, quantity: str, amount: str) -> str:
    """A completed sale paid by pix"""
    body = {
        "storeId": api.store(session),
        "complete": True,
        "items": [{"productId": product, "quantity": quantity}],
        "payments": [{"paymentMethodId": method_id(api, session, "pix"), "amount": amount}],
    }
    return api.create(session, "/v1/sales-orders", body)


def test_the_price_list_in_the_three_formats(api):
    o = api.signup("Loja A")
    category = api.create(o, "/v1/product-categories", {"name": "Acessórios"})
    unit = api.unit_id(o, "UN")
    capa = {
        "sku": "CAPA",
        "name": "Capa de silicone",
        "unitId": unit,
        "categoryId": category,
        "salePrice": "1234.5",
        "costPrice": "10",
    }
    api.create(o, "/v1/products", capa)
    api.create(o, "/v1/products", {"sku": "PEL", "name": "Película", "unitId": unit, "salePrice": "20"})
    catalog = report(api, o, "/v1/reports")
    assert "price-list" in all_of(catalog, "id")
    assert "categoryId" in all_of(at(find(catalog, "id", "price-list"), "params"), "name")
    listed = report(api, o, "/v1/reports/price-list")
    assert all_of(at(listed, "rows"), "name") == ["Capa de silicone", "Película"]
    assert all_of(at(listed, "rows"), "group") == ["Acessórios", "Sem categoria"]
    assert s(listed, "rows[0].salePrice") == "1234.50"
    assert "cost" not in all_of(at(listed, "columns"), "key")
    assert s(listed, "totals.count") == "2"
    assert "margin" in all_of(at(report(api, o, "/v1/reports/price-list?withCost=true"), "columns"), "key")
    csv = api.get("/v1/reports/price-list?format=csv", o)
    assert csv.status == 200
    assert csv.headers["Content-Disposition"].startswith('attachment; filename="lista-de-precos-')
    assert csv.text().startswith("﻿Categoria;SKU;"), csv.text()
    assert "Acessórios;CAPA;;Capa de silicone;UN;1234,50;" in csv.text(), csv.text()
    text = pdf(api, o, "/v1/reports/price-list?format=pdf&categoryId=" + category)
    for part in ("Lista de preços", "Categoria: Acessórios", "Capa de silicone", "R$ 1.234,50", "Página 1 de 1"):
        assert part in text, text
    assert "Película" not in text


def test_the_csv_starts_with_the_byte_order_mark(api):
    o = api.signup("Loja A")
    reply = api.get("/v1/reports/price-list?format=csv", o)
    assert reply.status == 200
    assert reply.body.startswith(b"\xef\xbb\xbf")
    assert reply.headers["Content-Type"].startswith("text/csv")


def test_an_empty_report_is_a_pdf_with_the_message(api):
    o = api.signup("Loja A")
    text = pdf(api, o, "/v1/reports/price-list?format=pdf&kind=service")
    assert "Nenhum registro encontrado para os filtros informados." in text, text


def test_the_parameters_are_checked(api):
    o = api.signup("Loja A")
    wrong = api.get("/v1/reports/price-list?kind=nada", o).expect(422)
    assert isinstance(at(wrong, "errors")["kind"], list)
    for path in ("/v1/reports/price-list?categoryId=x", "/v1/reports/price-list?format=xls"):
        api.get(path, o).expect(422)
    api.get("/v1/reports/nada", o).expect(404)
    technician = api.member(o, "technician")
    assert "stock-position" not in all_of(report(api, technician, "/v1/reports"), "id")


def test_every_report_runs_in_the_three_formats(api):
    o = api.signup("Loja A")
    a, b = report_stocked(api, o, "A", "50"), report_stocked(api, o, "B", "20")
    session = open_cash(api, o, "50")
    sold(api, o, a, "2", "100")
    sold(api, o, b, "1", "20")
    count = api.create(o, "/v1/inventory-counts", {"warehouseId": default_warehouse(api, o), "scope": "full"})
    api.action(f"/v1/inventory-counts/{count}/start", o).expect(200)
    today = sao_paulo_today().isoformat()
    values = {
        "dateFrom": today,
        "dateTo": today,
        "kind": "receivable",
        "sessionId": session,
        "countId": count,
        "month": today[:7],
    }
    catalog = report(api, o, "/v1/reports")
    assert len(catalog) == 16
    for entry in catalog:
        id_ = entry["id"]
        query = f"/v1/reports/{id_}?"
        for param in entry["params"]:
            name = param["name"]
            if name in values and (param["required"] is True or id_ == "dre"):
                query += f"{name}={quote(values[name])}&"
        assert s(report(api, o, query + "format=json"), "report") == id_
        csv = api.get(query + "format=csv", o)
        assert csv.status == 200, f"{id_}: {csv.text()}"
        assert "Loja A" in pdf(api, o, query + "format=pdf"), id_
    # The stock at cost: 8 × 4 + 9 × 4
    assert s(report(api, o, "/v1/reports/stock-valuation"), "totals.total") == "68.00"
    assert "R$ 68,00" in pdf(api, o, "/v1/reports/stock-valuation?format=pdf")
    # A takes 83,33% (A, the first is always A); B closes the 100,00% (C, after 95%)
    period = f"dateFrom={today}&dateTo={today}"
    abc = report(api, o, "/v1/reports/abc-curve?" + period)
    assert all_of(at(abc, "rows"), "sku") == ["A", "B"]
    assert all_of(at(abc, "rows"), "percent") == ["83.33", "16.67"]
    assert all_of(at(abc, "rows"), "cumulative") == ["83.33", "100.00"]
    assert all_of(at(abc, "rows"), "abcClass") == ["A", "C"]
    assert s(abc, "notes[0]") == "Classe A: 1 produto (50,00% dos itens, 83,33% do valor)"
    text = pdf(api, o, "/v1/reports/abc-curve?format=pdf&" + period)
    for part in ("83,33%", "100,00%", "Critério: faturamento"):
        assert part in text, text
    sales = report(api, o, "/v1/reports/sales?groupBy=payment_method&" + period)
    assert s(sales, "rows[0].label") == "PIX"
    assert s(sales, "rows[0].total") == "120.00"
    low = report(api, o, "/v1/reports/low-stock")
    assert all_of(at(low, "rows"), "sku") == ["A", "B"]
    assert all_of(at(low, "rows"), "suggestion") == ["12.0000", "11.0000"]
    assert s(report(api, o, "/v1/reports/cash-session?sessionId=" + session), "notes[0]") == "Abertura: R$ 50,00"


def test_a_company_sees_only_its_data(api):
    first = api.signup("Loja A")
    secret = {"sku": "SEGREDO", "name": "Produto secreto", "unitId": api.unit_id(first, "UN"), "salePrice": "10"}
    api.create(first, "/v1/products", secret)
    count = api.create(first, "/v1/inventory-counts", {"warehouseId": default_warehouse(api, first), "scope": "full"})
    session = open_cash(api, first, "10")
    second = api.signup("Loja B")
    text = pdf(api, second, "/v1/reports/price-list?format=pdf")
    assert "Loja B" in text
    assert "Produto secreto" not in text and "Loja A" not in text, text
    # The reports of a document of another company do not find it
    api.get("/v1/reports/cash-session?sessionId=" + session, second).expect(404)
    api.get("/v1/reports/inventory-count-sheet?countId=" + count, second).expect(404)


def test_the_period_is_limited(api):
    o = api.signup("Loja A")
    for path in ("/v1/reports/sales?dateFrom=2026-01-01", "/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02"):
        wrong = api.get(path, o).expect(422)
        assert isinstance(at(wrong, "errors")["dateTo"], list), path
    api.get("/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01", o).expect(422)
    wrong = api.get("/v1/reports/dre", o).expect(422)
    assert isinstance(at(wrong, "errors")["month"], list)
    january = report(api, o, "/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31")
    assert s(january, "filters[0]") == "Período: 01/01/2026 a 31/01/2026"


def test_a_seller_sees_only_their_sales_in_the_reports(api):
    o = api.signup("Loja A")
    a = report_stocked(api, o, "A", "50")
    seller = api.member(o, "seller")
    open_cash(api, o, "50")
    open_cash(api, seller, "50")
    sold(api, o, a, "1", "50")
    sold(api, seller, a, "2", "100")
    today = sao_paulo_today().isoformat()
    period = f"dateFrom={today}&dateTo={today}"
    path = "/v1/reports/sales-orders?" + period
    assert s(report(api, o, path), "totals.total") == "150.00"
    assert s(report(api, seller, path), "totals.total") == "100.00"
    # Without products.view_cost, no cost columns
    assert "margin" not in all_of(at(report(api, seller, "/v1/reports/sales?" + period), "columns"), "key")
    api.get("/v1/reports/stock-position", seller).expect(403)


def test_the_dashboard_sums_the_period(api):
    o = api.signup("Loja A")
    a = report_stocked(api, o, "A", "50")
    open_cash(api, o, "50")
    sold(api, o, a, "2", "100")
    sold(api, o, a, "1", "50")
    summary = report(api, o, "/v1/dashboard/summary?period=7d")
    assert s(summary, "sales.current.count") == "2"
    assert s(summary, "sales.current.total") == "150.00"
    assert s(summary, "sales.current.averageTicket") == "75.00"
    assert s(summary, "sales.previous.count") == "0"
    assert s(summary, "serviceOrders[0].status") == "open"
    assert s(summary, "receivable.overdue") == "0.00"
    assert "Conta bancária" in all_of(at(summary, "accounts"), "name")
    assert s(summary, "lowStock") == "1"
    assert s(summary, "topProducts[0].sku") == "A"
    assert s(summary, "topProducts[0].quantity") == "3.0000"
    chart = report(api, o, "/v1/dashboard/sales-chart?period=7d")
    assert len(chart) == 7
    assert s(chart, "[6].total") == "150.00"
    assert len(report(api, o, "/v1/dashboard/sales-chart?period=month&groupBy=month")) == 1
    api.get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01", o).expect(422)
    # A technician sees the dashboard, but not the money
    technician = api.member(o, "technician")
    limited = report(api, technician, "/v1/dashboard/summary")
    assert s(limited, "sales.current.count") == "0"
    assert at(limited, "accounts") is None
