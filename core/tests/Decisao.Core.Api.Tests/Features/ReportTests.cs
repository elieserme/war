using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Tests.Infrastructure;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Reports in JSON, CSV and PDF from the same query, and the dashboard.</summary>
[Collection("api")]
public sealed partial class ReportTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string Day(int days) => DateTime.UtcNow.AddHours(-3).AddDays(days).ToString("yyyy-MM-dd");

    private static string PdfText(byte[] data)
    {
        using var document = PdfDocument.Open(data);
        var text = new StringBuilder();
        foreach (var page in document.GetPages())
            text.AppendLine(ContentOrderTextExtractor.GetText(page));
        return text.ToString();
    }

    private async Task<string> Pdf(Session session, string path)
    {
        var reply = await Api.Get(path, session);
        Assert.True(reply.Status == 200, reply.Text);
        Assert.Equal("application/pdf", reply.ContentType);
        Assert.Equal("no-store", reply.Header("Cache-Control"));
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(reply.Bytes, 0, 5));
        return PdfText(reply.Bytes);
    }

    private static void Has(string text, string part) => Assert.True(text.Contains(part), $"no \"{part}\" in:\n{text}");

    private async Task<JsonNode> Report(Session session, string path) => (await Api.Get(path, session)).Expect(200);

    private async Task<string> Unit(Session o) => (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");

    private async Task<string> Warehouse(Session o) => (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private async Task<string> Method(Session o, string kind) => (await Api.Get("/v1/payment-methods?kind=" + kind, o)).Expect(200)[0].S("id");

    private async Task<string> OpenCash(Session o, string opening) => (await Api.Post("/v1/cash-sessions/open", new
    {
        storeId = await Store(o),
        financialAccountId = (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("financialAccountId"),
        openingAmount = opening,
    }, o)).Expect(201).S("id");

    private async Task<string> Stocked(Session o, string sku, string price)
    {
        var id = await Api.Create(o, "/v1/products", new { sku, name = "Produto " + sku, unitId = await Unit(o), salePrice = price, minStock = "20" });
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = await Warehouse(o),
            reason = "initial",
            items = new[] { new { productId = id, quantity = "10", unitCost = "4" } },
        }, o)).Expect(201);
        return id;
    }

    private async Task<string> Sold(Session o, string product, string quantity, string amount) => await Api.Create(o, "/v1/sales-orders", new
    {
        storeId = await Store(o),
        complete = true,
        items = new[] { new { productId = product, quantity } },
        payments = new[] { new { paymentMethodId = await Method(o, "pix"), amount } },
    });

    [Fact]
    public void ValuesAreFormattedAsInBrazil()
    {
        static decimal D(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);
        Assert.Equal("R$ 1.234,50", Cells.Brl(D("1234.5")));
        Assert.Equal("R$ 0,00", Cells.Brl(D("-0.004")));
        Assert.Equal("R$ -1.234.567,89", Cells.Brl(D("-1234567.891")));
        Assert.Equal("12,5", Cells.FormatCell(D("12.5000"), "quantity"));
        Assert.Equal("33,33%", Cells.FormatCell(D("33.333"), "percent"));
        Assert.Equal("12.345", Cells.FormatCell(12345L, "integer"));
        Assert.Equal("1234,50", Cells.Text(D("1234.50")));
        Assert.Equal("12.345.678/0001-95", Cells.Cnpj("12345678000195"));
        Assert.Equal("50.00", Cells.PercentOf(1, 2).ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task LongReportsRepeatHeadersAndTreatMarkupAsText()
    {
        var rows = Enumerable.Range(1, 160).Select(i =>
            new Dictionary<string, string?> { ["name"] = $"Peça {i} #panic(1)", ["value"] = "12.50" }).ToArray();
        var data = new ReportDataResponse("items", "Estoque", DateTimeOffset.UtcNow.ToString("O"),
            [new("name", "Descrição", "text"), new("value", "Preço", "money")],
            rows, new Dictionary<string, string> { ["value"] = "2000.00" }, [], []);
        using var output = new MemoryStream();
        await TabularReport.WriteAsync(output, data, false, new PdfCompanyHeader("Loja A", ""), default);
        using var pdf = PdfDocument.Open(output.ToArray());
        Assert.True(pdf.NumberOfPages > 1);
        foreach (var page in pdf.GetPages())
            Assert.Contains("Descrição", ContentOrderTextExtractor.GetText(page));
        var text = PdfText(output.ToArray());
        Assert.Contains("Peça 160 #panic(1)", text);
        Assert.Contains("R$ 2.000,00", text);
    }

    [Fact]
    public async Task EachReportRendersWithRowsAndWithout()
    {
        var header = new PdfCompanyHeader("Loja Exemplo", "12345678000195", null, "Maria Souza");
        foreach (var entry in ReportsEndpoints.Catalog)
        {
            var rows = new List<Dictionary<string, string?>>();
            for (var i = 0; i < 60; i++)
            {
                var row = new Dictionary<string, string?>(StringComparer.Ordinal) { ["group"] = $"Grupo {i / 20}" };
                foreach (var col in entry.Columns)
                {
                    row[col.Key] = col.Kind switch
                    {
                        "money" => (1234.50m + i).ToString("0.00", CultureInfo.InvariantCulture),
                        "quantity" => "12.5000",
                        "percent" => "33.33",
                        "integer" => i.ToString(CultureInfo.InvariantCulture),
                        "date" => new DateOnly(2026, 7, 1).AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        "datetime" => DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        _ => $"Texto com acentuação {i}"
                    };
                }
                rows.Add(row);
            }

            foreach (var rSet in new[] { rows.ToArray(), Array.Empty<Dictionary<string, string?>>() })
            {
                var data = new ReportDataResponse(
                    entry.Id,
                    entry.Title,
                    DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    entry.Columns,
                    rSet,
                    new Dictionary<string, string>(),
                    ["Período: 01/07/2026 a 30/09/2026"],
                    rSet.Length > 0 ? ["Nota de exemplo"] : []);
                using var output = new MemoryStream();
                await TabularReport.WriteAsync(output, data, entry.Orientation == "landscape", header, default);
                var pdf = output.ToArray();
                Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
                Assert.Contains("%%EOF", Encoding.ASCII.GetString(pdf, pdf.Length - 16, 16));
                using var document = PdfDocument.Open(pdf);
                var page = document.GetPage(1);
                Assert.Equal(entry.Orientation == "landscape", page.Width > page.Height);
                var first = ContentOrderTextExtractor.GetText(page);
                Assert.Contains("Loja Exemplo", first);
                Assert.Contains("01/07/2026", first);
                Assert.Contains("Maria Souza", first);
                var last = ContentOrderTextExtractor.GetText(document.GetPage(document.NumberOfPages));
                Assert.Contains(rSet.Length > 0 ? "Nota de exemplo" : "Nenhum registro", last);
            }
        }
    }

    [Theory]
    [InlineData("nfe", "DANFE NF-e")]
    [InlineData("nfce", "DANFE NFC-e")]
    public async Task FiscalCopiesKeepTheTestWarning(string kind, string title)
    {
        var bytes = await PdfDocumentRenderer.RenderSimpleDanfeAsync(kind, "1", "42", null,
            "homologacao", "authorized", "Loja Teste", "11222333000181", "Cliente Teste",
            199.90m, "PV-000042", default);
        var text = PdfText(bytes);
        Assert.Contains(title, text);
        Assert.Contains("SEM VALOR FISCAL", text);
        Assert.Contains("PV-000042", text);
        Assert.Contains("R$ 199,90", text);
    }

    [Fact]
    public async Task ServiceInvoicePreviewKeepsTheServiceAndTotal()
    {
        var bytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(
            new("42", "Loja Teste", "11222333000181", "Cliente Teste", "Revisão #1", 1234.56m), default);
        var text = PdfText(bytes);
        Assert.Contains("DANFSe", text);
        Assert.Contains("Revisão #1", text);
        Assert.Contains("R$ 1.234,56", text);
    }

    [Fact]
    public async Task FiscalCopyInProductionKeepsAccessKeyWithoutTestWarning()
    {
        const string key = "12345678901234567890123456789012345678901234";
        var bytes = await PdfDocumentRenderer.RenderSimpleDanfeAsync("nfe", "1", "42", key,
            "producao", "authorized", "Loja Teste", "11222333000181", "Cliente Teste",
            199.90m, "PV-000042", default);
        var text = PdfText(bytes);
        Assert.Contains(key, text);
        Assert.DoesNotContain("SEM VALOR FISCAL", text);
    }

    [Fact]
    public async Task LongServiceInvoicePaginatesAndKeepsTotalOnLastPage()
    {
        var description = string.Join("\n", Enumerable.Range(1, 150).Select(i => $"Revisão do item {i}"));
        var bytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(
            new("42", "Loja Teste", "11222333000181", "Cliente Teste", description, 1234.56m), default);
        using var document = PdfDocument.Open(bytes);
        Assert.True(document.NumberOfPages > 1);
        var last = ContentOrderTextExtractor.GetText(document.GetPage(document.NumberOfPages));
        Assert.Contains("DANFSe", last);
        Assert.Contains("Revisão do item 150", last);
        Assert.Contains("R$ 1.234,56", last);
    }

    [Fact]
    public async Task CancelledReportWritesNoBytes()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var output = new MemoryStream();
        var data = new ReportDataResponse("items", "Estoque", DateTimeOffset.UtcNow.ToString("O"),
            [new("name", "Descrição", "text")], [], [], [], []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TabularReport.WriteAsync(output, data, false, new PdfCompanyHeader("Loja", ""), cancellation.Token));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task ThePriceListInTheThreeFormats()
    {
        var o = await Api.SignUp("Loja A");
        var cat = await Api.Create(o, "/v1/product-categories", new { name = "Acessórios" });
        var unit = await Unit(o);
        await Api.Create(o, "/v1/products", new { sku = "CAPA", name = "Capa de silicone", unitId = unit, categoryId = cat, salePrice = "1234.5", costPrice = "10" });
        await Api.Create(o, "/v1/products", new { sku = "PEL", name = "Película", unitId = unit, salePrice = "20" });
        var catalog = await Report(o, "/v1/reports");
        Assert.Contains("price-list", catalog.All("id"));
        Assert.Contains("categoryId", catalog.AsArray().First(r => r.S("id") == "price-list")!["params"].All("name"));
        var list = await Report(o, "/v1/reports/price-list");
        Assert.Equal(["Capa de silicone", "Película"], list["rows"].All("name"));
        Assert.Equal(["Acessórios", "Sem categoria"], list["rows"].All("group"));
        Assert.Equal("1234.50", list["rows"]![0].S("salePrice"));
        Assert.DoesNotContain("cost", list["columns"].All("key"));
        Assert.Equal("2", list.S("totals.count"));
        Assert.Contains("margin", (await Report(o, "/v1/reports/price-list?withCost=true"))["columns"].All("key"));
        var csv = await Api.Get("/v1/reports/price-list?format=csv", o);
        Assert.Equal(200, csv.Status);
        var disposition = csv.Header("Content-Disposition") ?? "";
        Assert.StartsWith("attachment; filename=\"lista-de-precos-", disposition);
        Assert.StartsWith("\uFEFFCategoria;SKU;", csv.Text);
        Assert.Contains("Acessórios;CAPA;;Capa de silicone;UN;1234,50;", csv.Text);
        var text = await Pdf(o, "/v1/reports/price-list?format=pdf&categoryId=" + cat);
        Has(text, "Lista de preços");
        Has(text, "Categoria: Acessórios");
        Has(text, "Capa de silicone");
        Has(text, "R$ 1.234,50");
        Has(text, "Página 1 de 1");
        Assert.DoesNotContain("Película", text);
    }

    [Fact]
    public async Task TheCsvStartsWithTheByteOrderMark()
    {
        var o = await Api.SignUp("Loja A");
        var reply = await Api.Get("/v1/reports/price-list?format=csv", o);
        Assert.Equal(200, reply.Status);
        Assert.Equal([0xEF, 0xBB, 0xBF], reply.Bytes[..3]);
        Assert.StartsWith("text/csv", reply.ContentType);
    }

    [Fact]
    public async Task TheListExportsAsCsv()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var unit = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");
        await Api.Create(o, "/v1/products", new { sku = "A1", name = "=HYPERLINK(\"x\")", unitId = unit, salePrice = "12.5", costPrice = "7" });
        await Api.Create(o, "/v1/products", new { sku = "B2", name = "Cabo; USB", unitId = unit, salePrice = "3" });
        var reply = await Api.Get("/v1/products/export?format=csv&sort=sku", o);
        Assert.Equal(200, reply.Status);
        Assert.StartsWith("text/csv", reply.ContentType);
        Assert.Contains("attachment", reply.Header("Content-Disposition"));
        Assert.Contains("product-", reply.Header("Content-Disposition"));
        Assert.Equal([0xEF, 0xBB, 0xBF], reply.Bytes[..3]);
        var lines = Encoding.UTF8.GetString(reply.Bytes[3..]).TrimEnd('\r', '\n').Split("\r\n");
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("id;", lines[0]);
        Assert.Contains(";sku;", lines[0]);
        Assert.Contains(";costPrice;", lines[0]);
        Assert.Contains(";A1;", lines[1]);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", lines[1]);
        Assert.Contains(";12,50;", lines[1]);
        Assert.Contains(";7,0000;", lines[1]);
        Assert.Contains(";\"Cabo; USB\";", lines[2]);
        var filtered = await Api.Get("/v1/products/export?format=csv&sku=B2", o);
        Assert.Equal(200, filtered.Status);
        Assert.Equal(2, filtered.Text.Split("\r\n").Length - 1);
        var hidden = await Api.Get("/v1/products/export?format=csv&sku=A1", seller);
        Assert.Equal(200, hidden.Status);
        Assert.DoesNotContain("7,0000", hidden.Text);
        var none = await Api.Get("/v1/products/export?sku=ZZ", o);
        Assert.Equal(200, none.Status);
        Assert.Contains("sku;", none.Text);
        Assert.Equal(1, none.Text.Split("\r\n").Length - 1);
        (await Api.Get("/v1/products/export?format=pdf", o)).Invalid("format");
        foreach (var path in new[] { "stores", "partners", "sales-orders", "financial-titles", "roles", "stock/transfers" })
            Assert.Equal(200, (await Api.Get($"/v1/{path}/export", o)).Status);
    }

    [Fact]
    public async Task AnEmptyReportIsAPdfWithTheMessage()
    {
        var o = await Api.SignUp("Loja A");
        Has(await Pdf(o, "/v1/reports/price-list?format=pdf&kind=service"), "Nenhum registro encontrado para os filtros informados.");
    }

    [Fact]
    public async Task TheParametersAreChecked()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Get("/v1/reports/price-list?kind=nada", o)).Invalid("kind");
        (await Api.Get("/v1/reports/price-list?categoryId=x", o)).Invalid("categoryId");
        (await Api.Get("/v1/reports/price-list?format=xls", o)).Invalid("format");
        (await Api.Get("/v1/reports/nada", o)).Expect(404);
        var technician = await Api.Member(o, "technician");
        Assert.DoesNotContain("stock-position", (await Report(technician, "/v1/reports")).All("id"));
    }

    [Fact]
    public async Task EveryReportRunsInTheThreeFormats()
    {
        var o = await Api.SignUp("Loja A");
        string a = await Stocked(o, "A", "50"), b = await Stocked(o, "B", "20");
        var session = await OpenCash(o, "50");
        await Sold(o, a, "2", "100");
        await Sold(o, b, "1", "20");
        var count = await Api.Create(o, "/v1/inventory-counts", new { warehouseId = await Warehouse(o), scope = "full" });
        (await Api.Post($"/v1/inventory-counts/{count}/start", new RawJson("null"), o)).Expect(200);
        var today = Day(0);
        var values = new Dictionary<string, string>
        {
            ["dateFrom"] = today, ["dateTo"] = today, ["kind"] = "receivable", ["sessionId"] = session, ["countId"] = count, ["month"] = today[..7],
        };
        var catalog = (await Report(o, "/v1/reports")).AsArray();
        Assert.Equal([
            "price-list", "stock-position", "stock-valuation", "stock-movements", "low-stock", "inventory-count-sheet",
            "abc-curve", "sales", "sales-orders", "commissions", "service-orders", "financial-titles", "cash-flow",
            "dre", "aging", "cash-session"
        ], catalog.All("id"));
        foreach (var entry in catalog)
        {
            Assert.False(entry!.AsObject().ContainsKey("requiresCatalogScope"));
            Assert.False(entry.AsObject().ContainsKey("requiresPeriod"));
            var id = entry.S("id");
            var query = "/v1/reports/" + id + "?";
            foreach (var param in entry!["params"]!.AsArray())
            {
                var name = param.S("name");
                if (values.TryGetValue(name, out var value) && (param.S("required") == "true" || id == "dre"))
                    query += name + "=" + Uri.EscapeDataString(value) + "&";
            }
            Assert.Equal(id, (await Report(o, query + "format=json")).S("report"));
            var csv = await Api.Get(query + "format=csv", o);
            Assert.True(csv.Status == 200, id + ": " + csv.Text);
            Has(await Pdf(o, query + "format=pdf"), "Loja A");
        }
        Assert.Equal("68.00", (await Report(o, "/v1/reports/stock-valuation")).S("totals.total"));
        Has(await Pdf(o, "/v1/reports/stock-valuation?format=pdf"), "R$ 68,00");
        var period = "dateFrom=" + today + "&dateTo=" + today;
        var abc = await Report(o, "/v1/reports/abc-curve?" + period);
        Assert.Equal(["A", "B"], abc["rows"].All("sku"));
        Assert.Equal(["83.33", "16.67"], abc["rows"].All("percent"));
        Assert.Equal(["83.33", "100.00"], abc["rows"].All("cumulative"));
        Assert.Equal(["A", "C"], abc["rows"].All("abcClass"));
        Assert.Equal("Classe A: 1 produto (50,00% dos itens, 83,33% do valor)", Json.Value(abc["notes"]![0]));
        var text = await Pdf(o, "/v1/reports/abc-curve?format=pdf&" + period);
        Has(text, "83,33%");
        Has(text, "100,00%");
        Has(text, "Critério: faturamento");
        var sales = await Report(o, "/v1/reports/sales?groupBy=payment_method&" + period);
        Assert.Equal("PIX", sales["rows"]![0].S("label"));
        Assert.Equal("120.00", sales["rows"]![0].S("total"));
        var low = await Report(o, "/v1/reports/low-stock");
        Assert.Equal(["A", "B"], low["rows"].All("sku"));
        Assert.Equal(["12.0000", "11.0000"], low["rows"].All("suggestion"));
        Assert.Equal("Abertura: R$ 50,00", Json.Value((await Report(o, "/v1/reports/cash-session?sessionId=" + session))["notes"]![0]));
    }

    [Fact]
    public async Task ACompanySeesOnlyItsData()
    {
        var first = await Api.SignUp("Loja A");
        await Api.Create(first, "/v1/products", new { sku = "SEGREDO", name = "Produto secreto", unitId = await Unit(first), salePrice = "10" });
        var count = await Api.Create(first, "/v1/inventory-counts", new { warehouseId = await Warehouse(first), scope = "full" });
        var session = await OpenCash(first, "10");
        var second = await Api.SignUp("Loja B");
        var text = await Pdf(second, "/v1/reports/price-list?format=pdf");
        Has(text, "Loja B");
        Assert.False(text.Contains("Produto secreto") || text.Contains("Loja A"), text);
        (await Api.Get("/v1/reports/cash-session?sessionId=" + session, second)).Expect(404);
        (await Api.Get("/v1/reports/inventory-count-sheet?countId=" + count, second)).Expect(404);
    }

    [Fact]
    public async Task ThePeriodIsLimited()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Get("/v1/reports/sales?dateFrom=2026-01-01", o)).Invalid("dateTo");
        (await Api.Get("/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02", o)).Invalid("dateTo");
        (await Api.Get("/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01", o)).Invalid("dateTo");
        (await Api.Get("/v1/reports/dre", o)).Invalid("month");
        Assert.Equal("Período: 01/01/2026 a 31/01/2026",
            Json.Value((await Report(o, "/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31"))["filters"]![0]));
    }

    [Fact]
    public async Task ASellerSeesOnlyTheirSalesInTheReports()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "50");
        var seller = await Api.Member(o, "seller");
        await OpenCash(o, "50");
        await OpenCash(seller, "50");
        await Sold(o, a, "1", "50");
        await Sold(seller, a, "2", "100");
        var period = "dateFrom=" + Day(0) + "&dateTo=" + Day(0);
        var path = "/v1/reports/sales-orders?" + period;
        Assert.Equal("150.00", (await Report(o, path)).S("totals.total"));
        Assert.Equal("100.00", (await Report(seller, path)).S("totals.total"));
        Assert.DoesNotContain("margin", (await Report(seller, "/v1/reports/sales?" + period))["columns"].All("key"));
        (await Api.Get("/v1/reports/stock-position", seller)).Problem(403, "forbidden");
    }

    [Fact]
    public async Task TheDashboardSumsThePeriod()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "50");
        await OpenCash(o, "50");
        await Sold(o, a, "2", "100");
        await Sold(o, a, "1", "50");
        var summary = await Report(o, "/v1/dashboard/summary?period=7d");
        Assert.Equal("2", summary.S("sales.current.count"));
        Assert.Equal("150.00", summary.S("sales.current.total"));
        Assert.Equal("75.00", summary.S("sales.current.averageTicket"));
        Assert.Equal("0", summary.S("sales.previous.count"));
        Assert.Equal("open", summary["serviceOrders"]![0].S("status"));
        Assert.Equal("0.00", summary.S("receivable.overdue"));
        Assert.Contains("Conta bancária", summary["accounts"].All("name"));
        Assert.Equal("1", summary.S("lowStock"));
        Assert.Equal("A", summary["topProducts"]![0].S("sku"));
        Assert.Equal("3.0000", summary["topProducts"]![0].S("quantity"));
        var chart = (await Report(o, "/v1/dashboard/sales-chart?period=7d")).AsArray();
        Assert.Equal(7, chart.Count);
        Assert.Equal("0.00", chart[0].S("total"));
        Assert.Equal("2", chart[6].S("count"));
        Assert.Equal("150.00", chart[6].S("total"));
        var weekly = (await Report(o, "/v1/dashboard/sales-chart?period=7d&groupBy=week")).AsArray();
        Assert.Equal("150.00", weekly[^1].S("total"));
        Assert.Single((await Report(o, "/v1/dashboard/sales-chart?period=month&groupBy=month")).AsArray());
        (await Api.Get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01", o)).Invalid("dateTo");
        var technician = await Api.Member(o, "technician");
        var limited = await Report(technician, "/v1/dashboard/summary");
        Assert.Equal("0", limited.S("sales.current.count"));
        Assert.Null(limited["accounts"]);
    }

    [Fact]
    public async Task TheEnumsHaveTheirLabels()
    {
        var o = await Api.SignUp("Loja A");
        var enums = await Report(o, "/v1/enums");
        Assert.Equal("Em diagnóstico", enums["serviceOrderStatus"]!.AsArray().First(e => e.S("value") == "diagnosing").S("label"));
        (await Api.Get("/v1/enums")).Problem(401, "unauthorized");
    }
}
