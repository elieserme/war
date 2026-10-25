using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Finance;

// Titles, installments, settlements, entries, transfers and statements (04 §10, §11.6)
public sealed class FinanceTest(ApiFactory factory) : ApiTest(factory)
{
    private async Task<string> Category(Session session, string code) =>
        (await Api.Get("/v1/financial-categories?code=" + code, session)).Expect(200).S("[0].id")!;

    private Task<string> Account(Session session, string name) =>
        Create(session, "/v1/financial-accounts", new { name, kind = "checking", openingBalance = "1000" });

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).DateTime);

    private async Task AssertBalance(Session session, string account, string expected) =>
        Assert.Equal(expected, (await Api.Get("/v1/financial-accounts/" + account, session)).Expect(200).S("currentBalance"));

    [Fact]
    public async Task ATitleIsSplitByTheTermWithTheCentsInTheFirst()
    {
        var owner = await Api.Signup("Loja A");
        var term = (await Api.Get("/v1/payment-terms?name=30/60/90", owner)).Expect(200).S("[0].id");
        var id = await Create(owner, "/v1/financial-titles", new
        {
            kind = "payable",
            description = "Aluguel",
            categoryId = await Category(owner, "2.05"),
            totalAmount = "100",
            paymentTermId = term,
            firstDueDate = "2026-11-01",
        });
        var title = (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200);
        Assert.Equal("TIT-000001", title.S("code"));
        Assert.Equal("open", title.S("status"));
        Assert.Equal("manual", title.S("sourceType"));
        Assert.Equal(["33.34", "33.33", "33.33"], title["installments"].All("amount"));
        Assert.Equal(["2026-12-01", "2026-12-31", "2027-01-30"], title["installments"].All("dueDate"));
        Assert.Equal("3", title.S("installments[0].installmentsCount"));
        // The installments given must add up to the total; the category must be of the kind
        Invalid(await Api.Post("/v1/financial-titles", new
        {
            kind = "payable",
            description = "Luz",
            categoryId = await Category(owner, "2.06"),
            totalAmount = "100",
            installments = new[] { new { dueDate = "2026-11-10", amount = "90" } },
        }, owner), "installments");
        Invalid(await Api.Post("/v1/financial-titles", new
        {
            kind = "receivable",
            description = "Luz",
            categoryId = await Category(owner, "2.06"),
            totalAmount = "100"
        }, owner), "categoryId");
    }

    [Fact]
    public async Task SettlementsPayTheInstallmentsAndMoveTheAccount()
    {
        var owner = await Api.Signup("Loja A");
        var bank = await Account(owner, "Banco");
        var id = await Create(owner, "/v1/financial-titles", new
        {
            kind = "receivable",
            description = "Serviço",
            categoryId = await Category(owner, "1.02"),
            totalAmount = "300",
            installments = new[]
            {
                new { dueDate = Today().AddDays(-10).ToString("yyyy-MM-dd"), amount = "100" },
                new { dueDate = Today().AddDays(30).ToString("yyyy-MM-dd"), amount = "200" },
            },
        });
        var installments = (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200)["installments"].All("id");
        // A past due installment is overdue; a part of it is settled with interest
        Assert.Equal([installments[0]], (await Api.Get("/v1/financial-installments?overdue=true", owner)).Expect(200).All("id"));
        var partial = (await Api.Post($"/v1/financial-installments/{installments[0]}/settle", new { accountId = bank, amount = "40", interest = "2" },
            owner)).Expect(200);
        Assert.Equal("partial", partial.S("status"));
        Assert.Equal("60.00", partial.S("remaining"));
        await AssertBalance(owner, bank, "1042.00");
        Assert.Equal("partial", (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200).S("status"));
        // More than what is left is refused; the rest, with a discount, pays it
        (await Api.Post($"/v1/financial-installments/{installments[0]}/settle", new { accountId = bank, amount = "61" }, owner)).Expect(422);
        Assert.Equal(["paid", "paid"], (await Api.Post("/v1/financial-installments/settle-batch", new
        {
            accountId = bank,
            items = new object[] { new { installmentId = installments[0], discount = "5" }, new { installmentId = installments[1] } },
        }, owner)).Expect(200).All("status"));
        await AssertBalance(owner, bank, "1297.00");
        var title = (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200);
        Assert.Equal("paid", title.S("status"));
        Assert.Equal("300.00", title.S("paidAmount"));
        // Reversing a settlement reopens its installment
        var settlements = (await Api.Get($"/v1/financial-transactions?accountId={bank}&kind=settlement", owner)).Expect(200);
        Assert.Equal(3, settlements.AsArray().Count);
        var settlement = settlements.S("[0].id");
        var reversal = (await Api.Post($"/v1/financial-transactions/{settlement}/reverse", null, owner)).Expect(200);
        Assert.Equal("reversal", reversal.S("kind"));
        Assert.Equal(settlement, reversal.S("reversalOf"));
        (await Api.Post($"/v1/financial-transactions/{settlement}/reverse", null, owner)).Problem(409, "already_reversed");
        Assert.Equal("partial", (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200).S("status"));
        // A title with settlements is neither cancelled nor changed
        (await Api.Post($"/v1/financial-titles/{id}/cancel", new { reason = "Erro" }, owner)).Problem(409, "title_has_settlements");
    }

    [Fact]
    public async Task EntriesAndTransfersMakeTheStatement()
    {
        var owner = await Api.Signup("Loja A");
        var bank = await Account(owner, "Banco");
        var other = await Account(owner, "Poupança");
        var today = Today().ToString("yyyy-MM-dd");
        Assert.Equal("849.50", (await Api.Post("/v1/financial-transactions", new
        {
            accountId = bank,
            direction = "debit",
            amount = "150.5",
            description = "Conta de luz",
            categoryId = await Category(owner, "2.06"),
        }, owner)).Expect(201).S("balanceAfter"));
        var transfer = await Create(owner, "/v1/financial-transfers", new { fromAccountId = bank, toAccountId = other, amount = "49.5" });
        await AssertBalance(owner, bank, "800.00");
        await AssertBalance(owner, other, "1049.50");
        var statement = (await Api.Get($"/v1/financial-accounts/{bank}/statement?dateFrom={today}&dateTo={today}", owner)).Expect(200);
        Assert.Equal("1000.00", statement.S("openingBalance"));
        Assert.Equal("200.00", statement.S("debits"));
        Assert.Equal("800.00", statement.S("closingBalance"));
        Assert.Equal(["manual", "transfer"], statement["transactions"].All("kind"));
        // A transfer is not changed; deleting it reverses both sides
        (await Api.Put("/v1/financial-transfers/" + transfer, new { fromAccountId = bank, toAccountId = other, amount = "1" }, owner)).Expect(409);
        (await Api.Delete("/v1/financial-transfers/" + transfer, owner)).Expect(204);
        await AssertBalance(owner, bank, "849.50");
        await AssertBalance(owner, other, "1000.00");
        // With entries, the opening balance no longer changes
        Invalid(await Api.Put("/v1/financial-accounts/" + bank, new { name = "Banco", kind = "checking", openingBalance = "10" }, owner), "openingBalance");
    }

    [Fact]
    public async Task ATitleWithoutSettlementsIsCancelled()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/financial-titles", new
        {
            kind = "payable",
            description = "Internet",
            categoryId = await Category(owner, "2.08"),
            totalAmount = "99.9",
        });
        var cancelled = (await Api.Post($"/v1/financial-titles/{id}/cancel", new { reason = "Lançado em dobro" }, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("cancelled", cancelled.S("installments[0].status"));
        var installment = (await Api.Get("/v1/financial-titles/" + id, owner)).Expect(200).S("installments[0].id");
        (await Api.Post($"/v1/financial-installments/{installment}/settle", new { accountId = await Account(owner, "Banco") }, owner)).Expect(409);
    }

    [Fact]
    public async Task FinanceNeedsItsPermissions()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var finance = await Api.Member(owner, "finance");
        (await Api.Get("/v1/financial-titles", seller)).Expect(403);
        (await Api.Get("/v1/financial-installments", seller)).Expect(403);
        (await Api.Get("/v1/financial-transactions", seller)).Expect(403);
        (await Api.Get("/v1/financial-installments", finance)).Expect(200);
        await Create(finance, "/v1/financial-titles", new
        {
            kind = "payable",
            description = "Água",
            categoryId = await Category(owner, "2.07"),
            totalAmount = "10"
        });
    }
}
