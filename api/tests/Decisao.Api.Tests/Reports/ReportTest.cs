using System.Text;
using Decisao.Api.Reports;
using Decisao.Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Decisao.Api.Tests.Reports;

// Reports in JSON, CSV and PDF from the same query (04 §12.2, 02 §17)
public sealed class ReportTest(ApiFactory factory) : ApiTest(factory)
{
    private static string Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).DateTime)
            .ToString("yyyy-MM-dd");

    // The text of a PDF report, as a reader would show it
    private async Task<string> Pdf(Session session, string path)
    {
        var reply = await Api.Send(HttpMethod.Get, path, token: session.AccessToken);
        Assert.True(reply.Code == 200, reply.Text);
        Assert.Equal("application/pdf", reply.ContentType);
        Assert.Equal("no-store", reply.Header("Cache-Control"));
        var body = await reply.Message.Content.ReadAsByteArrayAsync();
        return Text(body);
    }

    private static void Has(string text, string part) => Assert.True(text.Contains(part), $"No \"{part}\" in:\n{text}");

    public static string Text(byte[] pdf)
    {
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        using var document = PdfDocument.Open(pdf);
        return string.Join("\n", document.GetPages().Select(page => ContentOrderTextExtractor.GetText(page)));
    }

    // A product with 10 in the default warehouse at cost 4, minimum 20
    private async Task<string> Stocked(Session owner, string sku, string price)
    {
        var id = await Create(owner, "/v1/products", new { sku, name = "Produto " + sku, unitId = await UnitId(owner), salePrice = price, minStock = "20" });
        await Adjust(owner, await DefaultWarehouse(owner), "initial", new { productId = id, quantity = "10", unitCost = "4" });
        return id;
    }

    // A completed sale paid by pix
    private async Task<string> Sold(Session session, string product, string quantity, string amount) =>
        await Create(session, "/v1/sales-orders", new
        {
            storeId = await Store(session),
            complete = true,
            items = new[] { new { productId = product, quantity } },
            payments = new[] { new { paymentMethodId = await Method(session, "pix"), amount } },
        });

    [Fact]
    public async Task ThePriceListInTheThreeFormats()
    {
        var owner = await Api.Signup("Loja A");
        var category = await Create(owner, "/v1/product-categories", new { name = "Acessórios" });
        await Create(owner, "/v1/products", new
        {
            sku = "CAPA",
            name = "Capa de silicone",
            unitId = await UnitId(owner),
            categoryId = category,
            salePrice = "1234.5",
            costPrice = "10"
        });
        await Create(owner, "/v1/products", new { sku = "PEL", name = "Película", unitId = await UnitId(owner), salePrice = "20" });
        var catalog = (await Api.Get("/v1/reports", owner)).Expect(200);
        Assert.Contains("price-list", catalog.All("id"));
        Assert.Contains("categoryId", catalog.Find("id", "price-list")!["params"].All("name"));
        var report = (await Api.Get("/v1/reports/price-list", owner)).Expect(200);
        Assert.Equal(["Capa de silicone", "Película"], report["rows"].All("name"));
        Assert.Equal(["Acessórios", "Sem categoria"], report["rows"].All("group"));
        Assert.Equal("1234.50", report.S("rows[0].salePrice"));
        Assert.DoesNotContain("cost", report["columns"].All("key"));
        Assert.Equal("2", report.S("totals.count"));
        Assert.Contains("margin", (await Api.Get("/v1/reports/price-list?withCost=true", owner)).Expect(200)["columns"].All("key"));
        var csv = await Api.Get("/v1/reports/price-list?format=csv", owner);
        Assert.Equal(200, csv.Code);
        Assert.StartsWith("attachment; filename=\"lista-de-precos-", csv.Header("Content-Disposition"));
        Assert.StartsWith("﻿Categoria;SKU;", csv.Text.StartsWith('﻿') ? csv.Text : "﻿" + csv.Text);
        Assert.Contains("Acessórios;CAPA;;Capa de silicone;UN;1234,50;", csv.Text);
        var text = await Pdf(owner, "/v1/reports/price-list?format=pdf&categoryId=" + category);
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
        var owner = await Api.Signup("Loja A");
        var reply = await Api.Send(HttpMethod.Get, "/v1/reports/price-list?format=csv", token: owner.AccessToken);
        var bytes = await reply.Message.Content.ReadAsByteArrayAsync();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal("text/csv", reply.ContentType);
    }

    [Fact]
    public async Task AnEmptyReportIsAPdfWithTheMessage()
    {
        var owner = await Api.Signup("Loja A");
        Has(await Pdf(owner, "/v1/reports/price-list?format=pdf&kind=service"), "Nenhum registro encontrado para os filtros informados.");
    }

    [Fact]
    public async Task TheParametersAreChecked()
    {
        var owner = await Api.Signup("Loja A");
        Assert.NotNull((await Api.Get("/v1/reports/price-list?kind=nada", owner)).Expect(422)["errors"]!["kind"]);
        (await Api.Get("/v1/reports/price-list?categoryId=x", owner)).Expect(422);
        (await Api.Get("/v1/reports/price-list?format=xls", owner)).Expect(422);
        (await Api.Get("/v1/reports/nada", owner)).Expect(404);
        var technician = await Api.Member(owner, "technician");
        Assert.DoesNotContain("stock-position", (await Api.Get("/v1/reports", technician)).Expect(200).All("id"));
    }

    [Fact]
    public async Task EveryReportRunsInTheThreeFormats()
    {
        var owner = await Api.Signup("Loja A");
        var a = await Stocked(owner, "A", "50");
        var b = await Stocked(owner, "B", "20");
        var session = await OpenCash(owner, "50");
        await Sold(owner, a, "2", "100");
        await Sold(owner, b, "1", "20");
        var count = await Create(owner, "/v1/inventory-counts", new { warehouseId = await DefaultWarehouse(owner), scope = "full" });
        (await Api.Post($"/v1/inventory-counts/{count}/start", null, owner)).Expect(200);
        var today = Today();
        var values = new Dictionary<string, string>
        {
            ["dateFrom"] = today,
            ["dateTo"] = today,
            ["kind"] = "receivable",
            ["sessionId"] = session,
            ["countId"] = count,
            ["month"] = today[..7],
        };
        var catalog = (await Api.Get("/v1/reports", owner)).Expect(200).AsArray();
        Assert.Equal(16, catalog.Count);
        foreach (var report in catalog)
        {
            var id = report.S("id")!;
            var query = new StringBuilder($"/v1/reports/{id}?");
            foreach (var param in report!["params"]!.AsArray())
            {
                if (values.TryGetValue(param.S("name")!, out var value) && (param.S("required") == "True" || id == "dre"))
                {
                    query.Append(param.S("name")).Append('=').Append(value).Append('&');
                }
            }
            Assert.Equal(id, (await Api.Get(query + "format=json", owner)).Expect(200).S("report"));
            Assert.Equal(200, (await Api.Get(query + "format=csv", owner)).Code);
            Has(await Pdf(owner, query + "format=pdf"), "Loja A");
        }
        // The stock at cost: 8 × 4 + 9 × 4
        Assert.Equal("68.00", (await Api.Get("/v1/reports/stock-valuation", owner)).Expect(200).S("totals.total"));
        Has(await Pdf(owner, "/v1/reports/stock-valuation?format=pdf"), "R$ 68,00");
        // A takes 83,33% (A, the first is always A); B closes the 100,00% (C, after 95%)
        var abc = (await Api.Get($"/v1/reports/abc-curve?dateFrom={today}&dateTo={today}", owner)).Expect(200);
        Assert.Equal(["A", "B"], abc["rows"].All("sku"));
        Assert.Equal(["83.33", "16.67"], abc["rows"].All("percent"));
        Assert.Equal(["83.33", "100.00"], abc["rows"].All("cumulative"));
        Assert.Equal(["A", "C"], abc["rows"].All("abcClass"));
        Assert.Equal("Classe A: 1 produto (50,00% dos itens, 83,33% do valor)", abc.S("notes[0]"));
        var abcText = await Pdf(owner, $"/v1/reports/abc-curve?format=pdf&dateFrom={today}&dateTo={today}");
        Assert.True(abcText.Contains("83,33%") && abcText.Contains("100,00%") && abcText.Contains("Critério: faturamento"), abcText);
        var sales = (await Api.Get($"/v1/reports/sales?groupBy=payment_method&dateFrom={today}&dateTo={today}", owner)).Expect(200);
        Assert.Equal("PIX", sales.S("rows[0].label"));
        Assert.Equal("120.00", sales.S("rows[0].total"));
        var low = (await Api.Get("/v1/reports/low-stock", owner)).Expect(200);
        Assert.Equal(["A", "B"], low["rows"].All("sku"));
        Assert.Equal(["12.0000", "11.0000"], low["rows"].All("suggestion"));
        Assert.Equal("Abertura: R$ 50,00", (await Api.Get("/v1/reports/cash-session?sessionId=" + session, owner)).Expect(200).S("notes[0]"));
    }

    [Fact]
    public async Task ACompanySeesOnlyItsData()
    {
        var first = await Api.Signup("Loja A");
        await Create(first, "/v1/products", new { sku = "SEGREDO", name = "Produto secreto", unitId = await UnitId(first), salePrice = "10" });
        var second = await Api.Signup("Loja B");
        var text = await Pdf(second, "/v1/reports/price-list?format=pdf");
        Assert.True(text.Contains("Loja B") && !text.Contains("Produto secreto") && !text.Contains("Loja A"), text);
    }

    [Fact]
    public async Task ThePeriodIsLimited()
    {
        var owner = await Api.Signup("Loja A");
        Assert.NotNull((await Api.Get("/v1/reports/sales?dateFrom=2026-01-01", owner)).Expect(422)["errors"]!["dateTo"]);
        Assert.NotNull((await Api.Get("/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02", owner)).Expect(422)["errors"]!["dateTo"]);
        (await Api.Get("/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01", owner)).Expect(422);
        Assert.NotNull((await Api.Get("/v1/reports/dre", owner)).Expect(422)["errors"]!["month"]);
        Assert.Equal("Período: 01/01/2026 a 31/01/2026", (await Api.Get("/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31", owner))
            .Expect(200).S("filters[0]"));
    }

    [Fact]
    public async Task ASellerSeesOnlyTheirSales()
    {
        var owner = await Api.Signup("Loja A");
        var a = await Stocked(owner, "A", "50");
        var seller = await Api.Member(owner, "seller");
        await OpenCash(owner, "50");
        await OpenCash(seller, "50");
        await Sold(owner, a, "1", "50");
        await Sold(seller, a, "2", "100");
        var period = $"dateFrom={Today()}&dateTo={Today()}";
        Assert.Equal("150.00", (await Api.Get("/v1/reports/sales-orders?" + period, owner)).Expect(200).S("totals.total"));
        Assert.Equal("100.00", (await Api.Get("/v1/reports/sales-orders?" + period, seller)).Expect(200).S("totals.total"));
        // Without products.view_cost, no cost columns
        Assert.DoesNotContain("margin", (await Api.Get("/v1/reports/sales?" + period, seller)).Expect(200)["columns"].All("key"));
        (await Api.Get("/v1/reports/stock-position", seller)).Expect(403);
    }

    [Fact]
    public async Task TheDashboardSumsThePeriod()
    {
        var owner = await Api.Signup("Loja A");
        var a = await Stocked(owner, "A", "50");
        await OpenCash(owner, "50");
        await Sold(owner, a, "2", "100");
        await Sold(owner, a, "1", "50");
        var summary = (await Api.Get("/v1/dashboard/summary?period=7d", owner)).Expect(200);
        Assert.Equal("2", summary.S("sales.current.count"));
        Assert.Equal("150.00", summary.S("sales.current.total"));
        Assert.Equal("75.00", summary.S("sales.current.averageTicket"));
        Assert.Equal("0", summary.S("sales.previous.count"));
        Assert.Equal("open", summary.S("serviceOrders[0].status") ?? summary.S("serviceOrders.status[0]") ?? summary["serviceOrders"]!.AsArray()[0].S("status"));
        Assert.Equal("0.00", summary.S("receivable.overdue"));
        Assert.Contains("Conta bancária", summary["accounts"].All("name"));
        Assert.Equal("1", summary.S("lowStock"));
        Assert.Equal("A", summary.S("topProducts[0].sku"));
        Assert.Equal("3.0000", summary.S("topProducts[0].quantity"));
        var chart = (await Api.Get("/v1/dashboard/sales-chart?period=7d", owner)).Expect(200);
        Assert.Equal(7, chart.AsArray().Count);
        Assert.Equal("150.00", chart.S("[6].total"));
        Assert.Single((await Api.Get("/v1/dashboard/sales-chart?period=month&groupBy=month", owner)).Expect(200).AsArray());
        (await Api.Get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01", owner)).Expect(422);
        // A technician sees the dashboard, but not the money
        var technician = await Api.Member(owner, "technician");
        var limited = (await Api.Get("/v1/dashboard/summary", technician)).Expect(200);
        Assert.Equal("0", limited.S("sales.current.count"));
        Assert.Null(limited["accounts"]);
    }

    // Every report of the catalog renders, with many rows and without any (ReportTemplatesTest)
    [Fact]
    public async Task EachReportRendersWithRowsAndWithout()
    {
        var renderer = Api.Services.GetRequiredService<ReportRenderer>();
        var header = new ReportRenderer.Header("Loja Exemplo", "12.345.678/0001-95", null, "Exemplo", "Período: 01/07/2026 a 30/09/2026",
            DateTimeOffset.Now, "Maria Souza");
        foreach (var report in Decisao.Api.Reports.Reports.All)
        {
            var rows = Enumerable.Range(0, 60).Select(i => Sample(report, i)).ToList();
            foreach (var data in new[] { new Report.Data(report.Columns, rows, ["Nota de exemplo"]), new Report.Data(report.Columns, []) })
            {
                var pdf = await renderer.Pdf(report, data, ReportEndpoints.TotalsOf(data), header);
                Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
            }
        }
    }

    private static Report.Row Sample(Report report, int i)
    {
        var row = new Report.Row { ["group"] = "Grupo " + i / 20 };
        foreach (var column in report.Columns)
        {
            row[column.Key] = column.Type switch
            {
                Report.Money => 1234.5m + i,
                Report.Quantity => 12.5m,
                Report.Percent => 33.33m,
                Report.Integer => (long)i,
                Report.Date => new DateOnly(2026, 7, 1).AddDays(i),
                Report.DateTime => DateTimeOffset.Parse("2026-07-01T12:00:00Z"),
                _ => "Texto com acentuação " + i,
            };
        }
        return row;
    }
}
