using System.Text.Json.Nodes;
using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

/// <summary>Titles, installments, settlements, entries, transfers and statements (04 §10, §11.6)</summary>
[Collection("api")]
public sealed class FinanceTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> Category(Session o, string code) =>
        (await Api.Get("/v1/financial-categories?code=" + code, o)).Expect(200)[0].S("id");

    private Task<string> BankAccount(Session o, string name) =>
        Api.Create(o, "/v1/financial-accounts", new { name, kind = "checking", openingBalance = "1000" });

    private async Task<string> Balance(Session o, string account) =>
        (await Api.Get("/v1/financial-accounts/" + account, o)).Expect(200).S("currentBalance");

    private Task<Reply> Action(string path, Session o) => Api.Post(path, new RawJson("null"), o);

    /// <summary>Today in Brasília plus the days</summary>
    private static string Day(int days) => DateTime.UtcNow.AddHours(-3).AddDays(days).ToString("yyyy-MM-dd");

    [Fact]
    public async Task ATitleIsSplitByTheTermWithTheCentsInTheFirst()
    {
        var o = await Api.SignUp("Loja A");
        var term = (await Api.Get("/v1/payment-terms?name=30/60/90", o)).Expect(200)[0].S("id");
        var id = await Api.Create(o, "/v1/financial-titles", new
        {
            kind = "payable", description = "Aluguel", categoryId = await Category(o, "2.05"), totalAmount = "100",
            paymentTermId = term, firstDueDate = "2026-11-01",
        });
        var title = (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200);
        Assert.Equal("TIT-000001", title.S("code"));
        Assert.Equal("open", title.S("status"));
        Assert.Equal("manual", title.S("sourceType"));
        Assert.Equal(title.S("issueDate"), title.S("competenceDate"));
        Assert.False(title.AsObject().ContainsKey("paymentTermId"));
        Assert.Equal(["33.34", "33.33", "33.33"], title["installments"].All("amount"));
        Assert.Equal(["2026-12-01", "2026-12-31", "2027-01-30"], title["installments"].All("dueDate"));
        Assert.Equal("3", title["installments"]![0].S("installmentsCount"));
        Assert.Equal("33.33", title["installments"]![2].S("remaining"));
        // A PUT with the installments in another order numbers them by due date
        var changed = title.DeepClone().AsObject();
        var installments = new JsonArray(changed["installments"]!.AsArray().Reverse().Select(n => n!.DeepClone()).ToArray());
        installments[0]!["dueDate"] = "2026-11-15";
        changed["installments"] = installments;
        (await Api.Put("/v1/financial-titles/" + id, changed, o)).Expect(204);
        title = (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200);
        Assert.Equal(["2026-11-15", "2026-12-01", "2026-12-31"], title["installments"].All("dueDate"));
        Assert.Equal(["1", "2", "3"], title["installments"].All("installmentNumber"));
        Assert.Equal(["33.33", "33.34", "33.33"], title["installments"].All("amount"));
        // The installments given must add up to the total; the category must be of the kind
        var luz = await Category(o, "2.06");
        (await Api.Post("/v1/financial-titles", new { kind = "payable", description = "Luz", categoryId = luz, totalAmount = "100",
            installments = new[] { new { dueDate = "2026-11-10", amount = "90" } } }, o)).Invalid("installments");
        (await Api.Post("/v1/financial-titles", new { kind = "receivable", description = "Luz", categoryId = luz, totalAmount = "100" }, o))
            .Invalid("categoryId");
        (await Api.Post("/v1/financial-titles", new { kind = "payable", description = "Luz", categoryId = luz, totalAmount = "100",
            paymentTermId = Values.UuidV7() }, o)).Invalid("paymentTermId");
        (await Api.Post("/v1/financial-titles", new { kind = "payable", description = "Luz", categoryId = luz, totalAmount = "100",
            paymentTermId = "x" }, o)).Problem(400, "bad_request");
        (await Api.Post("/v1/financial-titles", new { kind = "payable", description = "Luz", categoryId = luz, totalAmount = "100",
            partnerId = Values.UuidV7() }, o)).Invalid("partnerId");
        Assert.Equal([id], (await Api.Get("/v1/financial-titles?dueFrom=2026-12-31&dueTo=2026-12-31", o)).Expect(200).All("id"));
        Assert.Equal("[]", (await Api.Get("/v1/financial-titles?dueFrom=2030-01-01", o)).Expect(200).ToJsonString());
        (await Api.Get("/v1/financial-titles?dueFrom=amanha", o)).Problem(400, "bad_request");
    }

    [Fact]
    public async Task SettlementsPayTheInstallmentsAndMoveTheAccount()
    {
        var o = await Api.SignUp("Loja A");
        var bank = await BankAccount(o, "Banco");
        string past = Day(-10), future = Day(30);
        var id = await Api.Create(o, "/v1/financial-titles", new
        {
            kind = "receivable", description = "Serviço", categoryId = await Category(o, "1.02"), totalAmount = "300",
            installments = new[] { new { dueDate = past, amount = "100" }, new { dueDate = future, amount = "200" } },
        });
        var installments = (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200)["installments"].All("id");
        // A past due installment is overdue; a part of it is settled with interest
        var overdue = (await Api.Get("/v1/financial-installments?overdue=true", o)).Expect(200);
        Assert.Equal([installments[0]], overdue.All("id"));
        Assert.Equal("true", overdue[0].S("overdue"));
        Assert.Equal("TIT-000001", overdue[0].S("titleCode"));
        Assert.Single((await Api.Get("/v1/financial-titles?overdue=true", o)).Expect(200).AsArray());
        var path = "/v1/financial-installments/" + installments[0] + "/settle";
        var partial = (await Api.Post(path, new { accountId = bank, amount = "40", interest = "2" }, o)).Expect(200);
        Assert.Equal("partial", partial.S("status"));
        Assert.Equal("60.00", partial.S("remaining"));
        Assert.Equal("1042.00", await Balance(o, bank));
        Assert.Equal("partial", (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200).S("status"));
        // More than what is left is refused; the rest, with a discount, pays it
        var problem = (await Api.Post(path, new { accountId = bank, amount = "61" }, o)).Expect(422);
        Assert.Equal(["O valor deve ser maior que zero e até 60."], problem["errors"]!["amount"]!.AsArray().Select(m => (string)m!).ToList());
        (await Api.Post(path, new { accountId = bank, paidAt = future }, o)).Invalid("paidAt");
        (await Api.Post(path, new { amount = "1" }, o)).Invalid("accountId");
        var settled = (await Api.Post("/v1/financial-installments/settle-batch", new
        {
            accountId = bank,
            items = new object[] { new { installmentId = installments[0], discount = "5" }, new { installmentId = installments[1] } },
        }, o)).Expect(200);
        Assert.Equal(["paid", "paid"], settled.All("status"));
        Assert.Equal("1297.00", await Balance(o, bank));
        var title = (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200);
        Assert.Equal("paid", title.S("status"));
        Assert.Equal("300.00", title.S("paidAmount"));
        Assert.Equal("5.00", title["installments"]![0].S("discountAmount"));
        (await Api.Post(path, new { accountId = bank }, o)).Problem(409, "invalid_status");
        // Reversing a settlement reopens its installment
        var settlements = (await Api.Get($"/v1/financial-transactions?accountId={bank}&kind=settlement", o)).Expect(200);
        Assert.Equal(3, settlements.AsArray().Count);
        var settlement = settlements[0].S("id");
        var reversal = (await Action($"/v1/financial-transactions/{settlement}/reverse", o)).Expect(200);
        Assert.Equal("reversal", reversal.S("kind"));
        Assert.Equal(settlement, reversal.S("reversalOf"));
        (await Action($"/v1/financial-transactions/{settlement}/reverse", o)).Problem(409, "already_reversed");
        (await Action($"/v1/financial-transactions/{reversal.S("id")}/reverse", o)).Problem(409, "not_reversible");
        Assert.Equal("partial", (await Api.Get("/v1/financial-titles/" + id, o)).Expect(200).S("status"));
        // A title with settlements is neither cancelled nor changed
        (await Api.Post($"/v1/financial-titles/{id}/cancel", new { reason = "Erro" }, o)).Problem(409, "title_has_settlements");
        (await Api.Delete("/v1/financial-titles/" + id, o)).Problem(409, "invalid_status");
        // The history of the title has each settlement and the reversal (the batch is one revision)
        Assert.Equal(["create", "update", "update", "update"], (await Api.Get($"/v1/financial-titles/{id}/revisions", o)).Expect(200).All("type"));
        (await Api.Post("/v1/financial-installments/settle-batch", new { accountId = bank, items = new[] { new { installmentId = Values.UuidV7() } } }, o))
            .Invalid("items[0].installmentId");
        (await Api.Post("/v1/financial-installments/settle-batch", new { accountId = bank, items = Array.Empty<object>() }, o)).Invalid("items");
        (await Api.Post($"/v1/financial-installments/{Values.UuidV7()}/settle", new { accountId = bank }, o)).Expect(404);
    }

    [Fact]
    public async Task EntriesAndTransfersMakeTheStatement()
    {
        var o = await Api.SignUp("Loja A");
        string bank = await BankAccount(o, "Banco"), other = await BankAccount(o, "Poupança");
        var today = Day(0);
        var created = await Api.Post("/v1/financial-transactions", new
        {
            accountId = bank, direction = "debit", amount = "150.5", description = "Conta de luz", categoryId = await Category(o, "2.06"),
        }, o);
        Assert.Contains("/v1/financial-transactions/", created.Header("Location"));
        Assert.Equal("849.50", created.Expect(201).S("balanceAfter"));
        (await Api.Post("/v1/financial-transactions", new
        {
            accountId = bank, direction = "credit", amount = "1", description = "X", categoryId = await Category(o, "2.06"),
        }, o)).Invalid("categoryId");
        var transfer = await Api.Create(o, "/v1/financial-transfers", new { fromAccountId = bank, toAccountId = other, amount = "49.5" });
        Assert.Equal("800.00", await Balance(o, bank));
        Assert.Equal("1049.50", await Balance(o, other));
        var statement = (await Api.Get($"/v1/financial-accounts/{bank}/statement?dateFrom={today}&dateTo={today}", o)).Expect(200);
        Assert.Equal("1000.00", statement.S("openingBalance"));
        Assert.Equal("200.00", statement.S("debits"));
        Assert.Equal("800.00", statement.S("closingBalance"));
        Assert.Equal(["manual", "transfer"], statement["transactions"].All("kind"));
        (await Api.Get($"/v1/financial-accounts/{bank}/statement?dateFrom=2026-02-01&dateTo=2026-01-01", o)).Invalid("dateFrom");
        // A transfer is not changed; deleting it reverses both sides
        (await Api.Put("/v1/financial-transfers/" + transfer, new { fromAccountId = bank, toAccountId = other, amount = "1" }, o)).Expect(409);
        (await Api.Post("/v1/financial-transfers", new { fromAccountId = bank, toAccountId = bank, amount = "1" }, o)).Invalid("toAccountId");
        (await Api.Delete("/v1/financial-transfers/" + transfer, o)).Expect(204);
        Assert.Equal("849.50", await Balance(o, bank));
        Assert.Equal("1000.00", await Balance(o, other));
        var transfers = (await Api.Get($"/v1/financial-transactions?accountId={bank}&kind=transfer", o)).Expect(200);
        (await Action($"/v1/financial-transactions/{transfers[0].S("id")}/reverse", o)).Problem(409, "not_reversible");
        // With entries, the opening balance no longer changes; other fields do
        (await Api.Put("/v1/financial-accounts/" + bank, new { name = "Banco", kind = "checking", openingBalance = "10" }, o)).Invalid("openingBalance");
        (await Api.Put("/v1/financial-accounts/" + bank, new { name = "Banco do Brasil", kind = "checking", openingBalance = "1000", currentBalance = "1" }, o))
            .Expect(204);
        Assert.Equal("849.50", await Balance(o, bank));
        // A new account changes its opening balance freely
        var fresh = await BankAccount(o, "Nova");
        (await Api.Put("/v1/financial-accounts/" + fresh, new { name = "Nova", kind = "checking", openingBalance = "10" }, o)).Expect(204);
        Assert.Equal("10.00", await Balance(o, fresh));
    }

    [Fact]
    public async Task ATitleWithoutSettlementsIsCancelled()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/financial-titles", new
        {
            kind = "payable", description = "Internet", categoryId = await Category(o, "2.08"), totalAmount = "99.9",
        });
        (await Api.Post($"/v1/financial-titles/{id}/cancel", new { }, o)).Invalid("reason");
        var cancelled = (await Api.Post($"/v1/financial-titles/{id}/cancel", new { reason = "Lançado em dobro" }, o)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("cancelled", cancelled["installments"]![0].S("status"));
        Assert.Equal("Lançado em dobro", cancelled.S("cancelReason"));
        var bank = await BankAccount(o, "Banco");
        (await Api.Post($"/v1/financial-installments/{cancelled["installments"]![0].S("id")}/settle", new { accountId = bank }, o))
            .Problem(409, "invalid_status");
        (await Api.Post($"/v1/financial-titles/{id}/cancel", new { reason = "De novo" }, o)).Problem(409, "invalid_status");
    }

    [Fact]
    public async Task TheChartOfAccountsIsATree()
    {
        var o = await Api.SignUp("Loja A");
        var tree = (await Api.Get("/v1/financial-categories/tree", o)).Expect(200);
        Assert.Equal(["1", "2"], tree.All("data.code"));
        Assert.Equal("1.01", tree[0]!["children"]![0].S("data.code"));
        string income = tree[0].S("data.id"), expense = tree[1].S("data.id");
        (await Api.Delete("/v1/financial-categories/" + income, o)).Problem(409, "system_record");
        (await Api.Post("/v1/financial-categories", new { name = "Aluguel recebido", kind = "income", parentId = expense }, o)).Invalid("parentId");
        var id = await Api.Create(o, "/v1/financial-categories", new { code = "1.99", name = "Outras", kind = "income", parentId = income });
        Assert.Equal("false", (await Api.Get("/v1/financial-categories/" + id, o)).Expect(200).S("isSystem"));
        var root = (await Api.Get("/v1/financial-categories/" + income, o)).Expect(200).AsObject();
        root["parentId"] = id;
        (await Api.Put("/v1/financial-categories/" + income, root, o)).Invalid("parentId");
        (await Api.Delete("/v1/financial-categories/" + id, o)).Expect(204);
        var center = await Api.Create(o, "/v1/cost-centers", new { code = "ADM", name = "Administrativo" });
        Assert.Equal([center], (await Api.Get("/v1/cost-centers?q=adm", o)).Expect(200).All("id"));
    }

    [Fact]
    public async Task FinanceNeedsItsPermissions()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var finance = await Api.Member(o, "finance");
        (await Api.Get("/v1/financial-titles", seller)).Expect(403);
        (await Api.Get("/v1/financial-installments", seller)).Expect(403);
        (await Api.Get("/v1/financial-transactions", seller)).Expect(403);
        (await Api.Get("/v1/financial-installments", finance)).Expect(200);
        var id = await Api.Create(finance, "/v1/financial-titles", new
        {
            kind = "payable", description = "Água", categoryId = await Category(o, "2.07"), totalAmount = "10",
        });
        Assert.Equal("10.00", (await Api.Get("/v1/financial-titles/" + id, finance)).Expect(200).S("totalAmount"));
    }

    [Fact]
    public async Task ADeletedTitleIsRestoredWithItsNumber()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/financial-titles", new
        {
            kind = "payable", description = "Gás", categoryId = await Category(o, "2.07"), totalAmount = "30",
        });
        (await Api.Delete("/v1/financial-titles/" + id, o)).Expect(204);
        var restored = (await Api.Post($"/v1/financial-titles/{id}/restore", new RawJson("null"), o)).Expect(200);
        Assert.Equal("TIT-000001", restored.S("code"));
        Assert.Equal("30.00", restored["installments"]![0].S("amount"));
    }
}
