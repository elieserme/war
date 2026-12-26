using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class FinanceTests
{
    [Fact]
    public async Task StatementCarriesEarlierEntriesAndRejectsSiblingAccounts()
    {
        var owner = await Api.SignUp("Principal");
        var bank = await BankAccount(owner, "Banco");
        var today = Day(0);
        await Api.Create(owner, "/v1/financial-transactions", new
        {
            accountId = bank, direction = "debit", amount = "12.75", description = "Energia",
            categoryId = await Category(owner, "2.06"), transactionDate = Day(-1),
        });
        await Api.Create(owner, "/v1/financial-transactions", new
        {
            accountId = bank, direction = "credit", amount = "20", description = "Venda",
            categoryId = await Category(owner, "1.01"), transactionDate = today,
        });
        var path = $"/v1/financial-accounts/{bank}/statement?dateFrom={today}&dateTo={today}";
        var statement = (await Api.Get(path, owner)).Expect(200);
        Assert.Equal("987.25", statement.S("openingBalance"));
        Assert.Equal("1007.25", statement.S("closingBalance"));
        Assert.Equal(["credit"], statement["transactions"].All("direction"));

        var sibling = Values.Cnpj();
        (await Api.Post("/v1/companies", new { cnpj = sibling, legalName = "Empresa", tradeName = "Filial" }, owner)).Expect(201);
        var switched = (await Api.Post("/v1/auth/switch-tenant", new { tenantId = sibling }, owner)).Expect(200);
        var other = TestApi.SessionOf(switched, owner.Email);
        (await Api.Get(path, other)).Expect(404);
        var report = (await Api.Get($"/v1/reports/dre?dateFrom={today}&dateTo={today}", other)).Expect(200);
        Assert.All(report["rows"]!.AsArray(), row => Assert.Equal("0.00", row.S("amount")));
    }

    [Fact]
    public async Task DreCombinesTitlesAndManualEntriesWithoutCountingSettlementsTwice()
    {
        var owner = await Api.SignUp("Loja");
        var bank = await BankAccount(owner, "Banco");
        var today = Day(0);
        var expense = await Category(owner, "2.06");
        var title = await Api.Create(owner, "/v1/financial-titles", new
        {
            kind = "receivable", description = "Venda", categoryId = await Category(owner, "1.01"),
            totalAmount = "100", installments = new[] { new { dueDate = today, amount = "100" } },
        });
        var installment = (await Api.Get("/v1/financial-titles/" + title, owner)).Expect(200)["installments"]![0].S("id");
        (await Api.Post($"/v1/financial-installments/{installment}/settle", new { accountId = bank }, owner)).Expect(200);
        await Api.Create(owner, "/v1/financial-titles", new
        {
            kind = "payable", description = "Energia", categoryId = expense, totalAmount = "15",
            installments = new[] { new { dueDate = today, amount = "15" } },
        });
        await Api.Create(owner, "/v1/financial-transactions", new
        {
            accountId = bank, direction = "debit", amount = "2.50", description = "Ajuste", categoryId = expense,
        });

        async Task Check(string period)
        {
            var report = (await Api.Get("/v1/reports/dre?" + period, owner)).Expect(200);
            var rows = report["rows"]!.AsArray();
            Assert.Equal("100.00", rows[0].S("amount"));
            Assert.Equal("-17.50", Assert.Single(rows, r => r.S("line").Trim().StartsWith("2.06 ", StringComparison.Ordinal)).S("amount"));
            Assert.Equal("82.50", rows[^1].S("amount"));
            Assert.Equal("82.50", rows[^1].S("percent"));
        }

        await Check("month=" + today[..7]);
        var settlements = (await Api.Get($"/v1/financial-transactions?accountId={bank}&kind=settlement", owner)).Expect(200);
        var id = Assert.Single(settlements.AsArray()).S("id");
        (await Action($"/v1/financial-transactions/{id}/reverse", owner)).Expect(200);
        await Check($"dateFrom={today}&dateTo={today}");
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
        (await Action($"/v1/financial-transfers/{transfer}/restore", o)).Expect(200);
        Assert.Equal("800.00", await Balance(o, bank));
        Assert.Equal("1049.50", await Balance(o, other));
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
        var child = await Api.Create(o, "/v1/financial-categories", new { name = "Detalhe", kind = "income", parentId = id });
        root["parentId"] = child;
        (await Api.Put("/v1/financial-categories/" + income, root, o)).Invalid("parentId");
        (await Api.Delete("/v1/financial-categories/" + child, o)).Expect(204);
        root["parentId"] = id;
        (await Api.Put("/v1/financial-categories/" + income, root, o)).Invalid("parentId");
        (await Api.Delete("/v1/financial-categories/" + id, o)).Expect(204);
        var center = await Api.Create(o, "/v1/cost-centers", new { code = "ADM", name = "Administrativo" });
        Assert.Equal([center], (await Api.Get("/v1/cost-centers?q=adm", o)).Expect(200).All("id"));
    }
}
