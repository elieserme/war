using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class FinanceOperationTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;
    private static string Yesterday => DateTime.UtcNow.AddHours(-3).AddDays(-1).ToString("yyyy-MM-dd");

    private async Task<(Session Owner, string Bank, string Title, string[] Parts)> SetupAsync()
    {
        var owner = await Api.SignUp("Loja");
        var bank = await Api.Create(owner, "/v1/financial-accounts", new { name = "Banco", kind = "checking", openingBalance = "1000" });
        var category = (await Api.Get("/v1/financial-categories?code=1.02", owner)).Expect(200)[0].S("id");
        var title = await Api.Create(owner, "/v1/financial-titles", new
        {
            kind = "receivable", description = "Serviço", categoryId = category, totalAmount = "200",
            installments = new[] { new { dueDate = Yesterday, amount = "100" }, new { dueDate = Yesterday, amount = "100" } }
        });
        var parts = (await Api.Get("/v1/financial-titles/" + title, owner)).Expect(200)["installments"].All("id");
        return (owner, bank, title, parts.ToArray());
    }

    [Fact]
    public async Task ConcurrentPartialPaymentsAndLostResponsesPostOnce()
    {
        var (owner, bank, title, parts) = await SetupAsync();
        var path = $"/v1/financial-installments/{parts[0]}/settle";
        var body = new { id = Values.UuidV7(), accountId = bank, paymentDate = Yesterday, amount = "30.00", expectedRemaining = "100.00" };
        var replies = await Task.WhenAll(Api.Post(path, body, owner), Api.Post(path, body, owner));
        var first = replies[0].Expect(200);
        Assert.Equal(first.ToJsonString(), replies[1].Expect(200).ToJsonString());
        Assert.Equal("70.00", first.S("remaining"));
        Assert.Equal(body.paymentDate, first.S("paidAt"));
        (await Api.Post(path, body with { amount = "31" }, owner)).Problem(409, "operation_conflict");
        (await Api.Post(path, body with { id = Values.UuidV7() }, owner)).Problem(409, "installment_changed");
        (await Api.Post($"/v1/financial-installments/{parts[1]}/settle", body, owner)).Problem(409, "operation_conflict");
        Assert.Equal("1030.00", (await Api.Get("/v1/financial-accounts/" + bank, owner)).Expect(200).S("currentBalance"));
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/financial-titles/{title}/revisions", owner)).Expect(200).All("type"));
        var entries = (await Api.Get($"/v1/financial-transactions?accountId={bank}&kind=settlement", owner)).Expect(200);
        Assert.Single(entries.AsArray());
        var reverse = $"/v1/financial-transactions/{entries[0].S("id")}/reverse";
        var request = new { id = Values.UuidV7() };
        var reversal = (await Api.Post(reverse, request, owner)).Expect(200);
        Assert.Equal(reversal.S("id"), (await Api.Post(reverse, request, owner)).Expect(200).S("id"));
        (await Api.Post(reverse, new { id = Values.UuidV7() }, owner)).Problem(409, "already_reversed");
        Assert.Equal(first.ToJsonString(), (await Api.Post(path, body, owner)).Expect(200).ToJsonString());
        Assert.Equal("1000.00", (await Api.Get("/v1/financial-accounts/" + bank, owner)).Expect(200).S("currentBalance"));
    }

    [Fact]
    public async Task AStaleBatchRollsBackAndASuccessfulBatchReplaysInOrder()
    {
        var (owner, bank, _, parts) = await SetupAsync();
        const string path = "/v1/financial-installments/settle-batch";
        var a = new { installmentId = parts[1], amount = "10", expectedRemaining = "100" };
        var b = new { installmentId = parts[0], amount = "20", expectedRemaining = "100" };
        var body = new { id = Values.UuidV7(), accountId = bank, paymentDate = Yesterday, items = new[] { a, b } };
        (await Api.Post(path, body with { items = new[] { a, b with { expectedRemaining = "99" } } }, owner))
            .Problem(409, "installment_changed");
        Assert.Equal("1000.00", (await Api.Get("/v1/financial-accounts/" + bank, owner)).Expect(200).S("currentBalance"));
        var paid = (await Api.Post(path, body, owner)).Expect(200);
        Assert.Equal(["90.00", "80.00"], paid.All("remaining"));
        Assert.Equal([body.paymentDate, body.paymentDate], paid.All("paidAt"));
        Assert.Equal(paid.ToJsonString(), (await Api.Post(path, body, owner)).Expect(200).ToJsonString());
        Assert.Equal("1030.00", (await Api.Get("/v1/financial-accounts/" + bank, owner)).Expect(200).S("currentBalance"));
    }

    [Fact]
    public async Task OperationsAreScopedAndOnlyMetadataIsAudited()
    {
        var id = Values.UuidV7();
        foreach (var amount in new[] { "12.00", "15.00" })
        {
            var (owner, bank, _, parts) = await SetupAsync();
            var path = $"/v1/financial-installments/{parts[0]}/settle";
            var request = new { id, accountId = bank, amount, paidAt = Yesterday };
            var payment = (await Api.Post(path, request, owner)).Expect(200);
            Assert.Equal(amount, payment.S("paidAmount"));
            Assert.Equal(request.paidAt, payment.S("paidAt"));
            (await Api.Post(path, new { amount, paidAt = request.paidAt, accountId = bank, id }, owner)).Expect(200);
            Assert.Equal(1L, await Api.Scalar<long>("""
                select count(*) from audit_logs
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
                  and entity_id = $2 and entity_name = 'FinancialOperation' and action = 'create'
                  and not (new_values ? 'body')
                """, owner.CompanyId, id));
        }
    }

    [Fact]
    public async Task ConflictingOrFuturePaymentDatesAreRejected()
    {
        var (owner, bank, _, parts) = await SetupAsync();
        var path = $"/v1/financial-installments/{parts[0]}/settle";
        (await Api.Post(path, new { accountId = bank, paymentDate = "2099-01-01" }, owner)).Invalid("paymentDate");
        (await Api.Post(path, new { accountId = bank, paymentDate = Yesterday, paidAt = "2020-01-01" }, owner)).Invalid("paymentDate");
    }
}
