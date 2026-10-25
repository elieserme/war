using Decisao.Api.Demo;
using Decisao.Api.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Api.Tests.Demo;

// The demonstration company (seed-demo, 08 §4)
[Collection(ApiCollection.Name)]
public sealed class DemoSeedTest(ApiFactory factory)
{
    private Support.Api Api { get; } = new(factory);

    private static async Task<long> Scalar(NpgsqlDataSource data, string sql, params object[] values)
    {
        await using var command = data.CreateCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.AddWithValue(value);
        }
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task TheDemoCompanyHas90DaysOfOperation()
    {
        var data = factory.Services.GetRequiredService<NpgsqlDataSource>();
        var cnpj = DemoSeed.Cnpj("DEMOT" + Random.Shared.Next(100, 999) + "0001");
        var options = new DemoOptions { Cnpj = cnpj, Password = "Demo-Teste-2026", Images = false };
        var result = await new DemoSeed(factory.CreateClient(), data, options, TextWriter.Null).Run();

        Assert.Equal(cnpj, result.CompanyId);
        Assert.Equal(["admin", "finance", "manager", "owner", "seller", "stock_keeper", "technician"], result.Users.Select(u => u.Role).Order());
        Assert.Equal(200, result.Counts["salesOrders"]);
        Assert.Equal(150, result.Counts["products"]);
        Assert.Equal(20, result.Counts["services"]);
        Assert.Equal(15, result.Counts["purchaseOrders"]);
        Assert.Equal(40, result.Counts["serviceOrders"]);
        Assert.Equal(30, result.Counts["customers"]);
        Assert.Equal(8, result.Counts["suppliers"]);
        Assert.Equal(3, await Scalar(data, "select count(*) from warehouse where tenant_id = $1", cnpj));

        // Every user signs in with the password; none of their e-mails waits to be sent
        foreach (var user in result.Users)
        {
            (await Api.Post("/v1/auth/signin", new { email = user.Email, password = options.Password })).Expect(200);
        }
        Assert.Equal(0, await Scalar(data, "select count(*) from email_outbox where company_id = $1", cnpj));

        // The operation spreads over the last 90 days, never in the future
        var today = Decisao.Api.Core.Clock.Today();
        Assert.True(await Scalar(data, "select count(distinct issue_date) from sales_order where tenant_id = $1", cnpj) > 60);
        Assert.Equal(0, await Scalar(data, "select count(*) from sales_order where tenant_id = $1 and (issue_date < $2 or completed_at > now())",
            cnpj, today.AddDays(-91)));
        Assert.Equal(0, await Scalar(data, "select count(*) from stock_movement where tenant_id = $1 and occurred_at > now()", cnpj));
        Assert.Equal(0, await Scalar(data, "select count(*) from financial_transaction where tenant_id = $1 and transaction_date > $2", cnpj, today));
        Assert.True(await Scalar(data, "select count(*) from sales_order where tenant_id = $1 and issue_date < $2", cnpj, today.AddDays(-60)) > 30);
        // Each cash session was closed; no stock went below zero; some receivables and payables are open
        Assert.Equal(0, await Scalar(data, "select count(*) from cash_session where tenant_id = $1 and status <> 'closed'", cnpj));
        Assert.Equal(0, await Scalar(data, "select count(*) from stock_balance where tenant_id = $1 and quantity < 0", cnpj));
        Assert.True(await Scalar(data, "select count(*) from financial_installment where tenant_id = $1 and status = 'open'", cnpj) > 0);
        Assert.True(await Scalar(data, "select count(distinct status) from service_order where tenant_id = $1", cnpj) >= 4);

        // The same company is not made twice
        var again = await Assert.ThrowsAsync<DemoException>(() =>
            new DemoSeed(factory.CreateClient(), data, options, TextWriter.Null).Run());
        Assert.Contains("already registered", again.Message);
    }
}
