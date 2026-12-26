using System.Text;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class ReportTests
{
    [Fact]
    public void CsvPreservesColumnOrderEscapingAndBrazilianFormats()
    {
        var report = new ReportDataResponse("example", "Example", "",
            [new("name", "Nome", "text"), new("price", "Preço", "money"), new("date", "Data", "date")],
            [
                new() { ["date"] = "2026-12-25", ["price"] = "12.50", ["name"] = "A;\"B\"\nC" },
                new() { ["name"] = "=1+2" }
            ], new(), [], []);

        var csv = Encoding.UTF8.GetString(ReportsEndpoints.RenderCsv(report));
        Assert.Equal("\uFEFFNome;Preço;Data\r\n\"A;\"\"B\"\"\nC\";12,50;25/12/2026\r\n'=1+2;;\r\n", csv);
    }

    [Fact]
    public async Task DateRequirementsMatchThePublicCatalog()
    {
        var owner = await Api.SignUp("Loja A");
        var catalog = await Report(owner, "/v1/reports");
        foreach (var entry in catalog.AsArray())
        {
            var parameters = entry!["params"]!.AsArray();
            if (!parameters.Any(p => p.S("name") == "dateFrom" && p.S("required") == "true")) continue;
            var path = "/v1/reports/" + entry.S("id");
            (await Api.Get(path, owner)).Invalid("dateFrom");
            (await Api.Get(path + "?dateFrom=" + Day(0), owner)).Invalid("dateTo");
        }
        (await Api.Get("/v1/reports/dre?dateTo=" + Day(0), owner)).Invalid("dateFrom");
        (await Api.Get("/v1/reports/dre?month=" + Day(0)[..7], owner)).Expect(200);
    }

    [Fact]
    public async Task LegacyReportsStayCallableAndLimitSalesToTheCaller()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var product = await Stocked(owner, "A", "50");
        await OpenCash(owner, "50");
        await OpenCash(seller, "50");
        await Sold(owner, product, "1", "50");
        await Sold(seller, product, "2", "100");

        const string path = "/v1/reports/sales-by-period";
        Assert.Equal("150.00", (await Report(owner, path)).S("totals.total"));
        Assert.Equal("100.00", (await Report(seller, path)).S("totals.total"));
        Assert.Equal("financial-installments", (await Report(owner, "/v1/reports/financial-installments")).S("report"));
        Assert.Equal("dre-summary", (await Report(owner, "/v1/reports/dre-summary")).S("report"));

        var otherStore = await Api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial 2" });
        var manager = await Api.Member(owner, "manager");
        (await Api.Put($"/v1/users/{await Api.MemberId(owner, manager.Email)}",
            new { roleIds = new[] { await Api.RoleId(owner, "manager") }, storeIds = new[] { otherStore }, status = "active" },
            owner)).Expect(200);
        Assert.Empty((await Report(manager, path))["rows"]!.AsArray());
    }
}
