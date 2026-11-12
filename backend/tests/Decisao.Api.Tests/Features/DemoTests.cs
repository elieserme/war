using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Validation;
using Decisao.Api.Demo;
using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

/// <summary>The demonstration company (seed-demo, 08 §4)</summary>
[Collection("api")]
public sealed class DemoTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public void TheValuesAreValid()
    {
        Assert.Equal("12345678000195", DemoValues.Cnpj("123456780001"));
        Assert.True(Cnpj.IsValid(DemoValues.Cnpj("DEMO12340001")));
        Assert.True(Cnpj.IsValidGtin(DemoValues.Gtin("200000000001")));
        Assert.Equal("clinica.bem.estar", DemoValues.Slug("Clínica Bem Estar"));
        Assert.Equal(123.90m, DemoValues.Round(123.456m));
        Assert.Equal(12.35m, DemoValues.Round(12.345m));
        Assert.Equal("7.00", DemoValues.Money(7));
        Assert.StartsWith("\u0089PNG", System.Text.Encoding.Latin1.GetString(DemoValues.CategoryPng("Áudio e vídeo", "#fdd835")[..4]));
    }

    [Fact]
    public void TheOptionsAreRead()
    {
        var o = DemoOptions.Parse(["--cnpj", "X", "--seed", "7", "--no-images"]);
        Assert.Equal(("X", 7UL, false), (o.Cnpj, o.Seed, o.Images));
        Assert.Throws<ArgumentException>(() => DemoOptions.Parse(["--what"]));
        Assert.Throws<ArgumentException>(() => DemoOptions.Parse(["--seed"]));
    }

    [Fact]
    public async Task TheDemoCompanyHas90DaysOfOperation()
    {
        var company = DemoValues.Cnpj($"DEMOT{Random.Shared.Next(100, 1000)}0001");
        var options = new DemoOptions { Cnpj = company, Password = "Demo-Teste-2026" };
        using var http = Api.NewClient();
        http.Timeout = TimeSpan.FromMinutes(5);
        MailOutbox.Held = true;
        DemoOutcome outcome;
        try
        {
            outcome = await DemoSeed.Run(http, fixture.AppUrl, options, verbose: false);
        }
        finally
        {
            MailOutbox.Held = false;
        }
        Assert.Equal(company, outcome.CompanyId);
        Assert.Equal("admin,finance,manager,owner,seller,stock_keeper,technician", string.Join(",", outcome.Users.Select(u => u.Role)));
        foreach (var (name, want) in new Dictionary<string, long>
        {
            ["salesOrders"] = 200, ["products"] = 150, ["services"] = 20, ["purchaseOrders"] = 15, ["serviceOrders"] = 40,
            ["customers"] = 30, ["suppliers"] = 8,
        })
        {
            Assert.True(outcome.Counts.GetValueOrDefault(name) == want, $"{name}: {outcome.Counts.GetValueOrDefault(name)}, want {want}");
        }
        async Task<long> Count(string sql) => await Api.Scalar<long>(sql, company);
        Assert.Equal(3, await Count("select count(*) from warehouse where tenant_id = $1"));
        Assert.Equal(12, await Count("select count(*) from product_category where tenant_id = $1 and image_path is not null"));
        // Every user signs in with the password; none of their e-mails waits to be sent
        foreach (var user in outcome.Users)
        {
            await Api.SignIn(user.Email, "Demo-Teste-2026");
        }
        Assert.Equal(0, await Count("select count(*) from email_outbox where company_id = $1"));
        // The operation spreads over the last 90 days, never in the future
        const string today = "(now() at time zone 'America/Sao_Paulo')::date";
        Assert.True(await Count("select count(distinct issue_date) from sales_order where tenant_id = $1") > 60);
        foreach (var sql in new[]
        {
            $"select count(*) from sales_order where tenant_id = $1 and (issue_date < {today} - 91 or completed_at > now())",
            "select count(*) from stock_movement where tenant_id = $1 and occurred_at > now()",
            $"select count(*) from financial_transaction where tenant_id = $1 and transaction_date > {today}",
            // Each cash session was closed; no stock went below zero
            "select count(*) from cash_session where tenant_id = $1 and status <> 'closed'",
            "select count(*) from stock_balance where tenant_id = $1 and quantity < 0",
        })
        {
            Assert.True(await Count(sql) == 0, sql);
        }
        Assert.True(await Count($"select count(*) from sales_order where tenant_id = $1 and issue_date < {today} - 60") > 30);
        // Some receivables and payables are open; the service orders went to several statuses
        Assert.True(await Count("select count(*) from financial_installment where tenant_id = $1 and status = 'open'") > 0);
        Assert.True(await Count("select count(distinct status) from service_order where tenant_id = $1") >= 4);
        // The same company is not made twice
        var again = await Assert.ThrowsAsync<DemoException>(() => DemoSeed.Run(http, fixture.AppUrl, options, verbose: false));
        Assert.Contains("already registered", again.Message);
    }
}
