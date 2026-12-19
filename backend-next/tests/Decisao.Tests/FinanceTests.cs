using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private static Task<Guid> AccountFor(HttpClient c, Guid? storeId = null, decimal openingBalance = 0) =>
        Create(c, "financial-accounts", new { storeId, openingBalance, kind = "checking", name = "Banco" });

    private static async Task<string> Current(HttpClient c, Guid id) =>
        Value(await Call(c, "../financial-accounts/" + id), "currentBalance");

    private static Guid FirstDue(JsonElement title) => Id(title.GetProperty("installments")[0]);

    [Fact]
    public async Task ReturnReducesOldestDueFirstAndPreservesCreditedBalanceOnSettlement()
    {
        using var c = await Shop("860012340007");
        var (warehouseId, productId) = await StockItem(c);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var accountId = await AccountFor(c, storeId, 100);
        var supplierId = await Supplier(c);
        var paymentTermId = await Create(c, "payment-terms", new { name = "30/60",
            installments = new[] { new { days = 30, percent = 50 }, new { days = 60, percent = 50 } } });
        var id = await Create(c, "purchase-receipts", new { warehouseId, supplierId, paymentTermId,
            items = new[] { new { productId, quantity = 10, unitCost = 5 } } });
        var path = "../purchase-receipts/" + id;
        var lineId = Id(FirstLine(await Call(c, path + "/confirm", new {})));
        var body = new { lineId, quantity = 6, expectedReturned = 0, reason = "Avaria" };
        await Call(c, path + "/return-item", body);
        await Call(c, path + "/return-item", body, 409);
        var title = await Call(c, "../financial-titles/" + id);
        Assert.Equal("30.00", Value(title, "creditedAmount"));
        Assert.Equal("20.00", Value(title, "remaining"));
        var parts = title.GetProperty("installments");
        Assert.Equal("25.00", Value(parts[0], "creditedAmount"));
        Assert.Equal("5.00", Value(parts[1], "creditedAmount"));
        Assert.Equal("partial", Value(parts[1], "status"));
        Assert.Empty((await Call(c, "../financial-titles?sourceType=purchase_return")).EnumerateArray());
        await Call(c, $"../financial-installments/{Id(parts[1])}/settle", new { accountId, amount = 20 });
        Assert.Equal("80.00", await Current(c, accountId));
        Assert.Equal("0.00", Value(await Call(c, "../financial-titles/" + id), "remaining"));
    }

    [Theory]
    [InlineData("860012340008", 30, "20.00", "10.00")]
    [InlineData("860012340009", 50, "0.00", "30.00")]
    public async Task ReturnCreatesOnlyExcessAsSupplierCredit(string tenant, int paid, string reduction, string excess)
    {
        using var c = await Shop(tenant);
        var (warehouseId, productId) = await StockItem(c);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var accountId = await AccountFor(c, storeId, 100);
        var supplierId = await Supplier(c);
        var id = await Create(c, "purchase-receipts", new { warehouseId, supplierId,
            items = new[] { new { productId, quantity = 10, unitCost = 5 } } });
        var path = "../purchase-receipts/" + id;
        var lineId = Id(FirstLine(await Call(c, path + "/confirm", new {})));
        var part = FirstDue(await Call(c, "../financial-titles/" + id));
        await Call(c, $"../financial-installments/{part}/settle", new { accountId, amount = paid });
        var payment = Id((await Call(c, "../financial-transactions"))[0]);
        var before = await Current(c, accountId);
        var body = new { lineId, quantity = 6, expectedReturned = 0, reason = "Avaria" };
        await Call(c, path + "/return-item", body);
        await Call(c, path + "/return-item", body, 409);
        Assert.Equal(before, await Current(c, accountId));
        var title = await Call(c, "../financial-titles/" + id);
        Assert.Equal(reduction, Value(title, "creditedAmount"));
        Assert.Equal("0.00", Value(title, "remaining"));
        var credits = await Call(c, "../financial-titles?sourceType=purchase_return");
        Assert.Equal(1, credits.GetArrayLength());
        var credit = credits[0];
        Assert.Equal("receivable", Value(credit, "kind"));
        Assert.Equal(supplierId, credit.GetProperty("partnerId").GetGuid());
        Assert.Equal(id, credit.GetProperty("originalReceiptId").GetGuid());
        Assert.Equal(excess, Value(credit, "remaining"));
        await Call(c, $"../financial-transactions/{payment}/reverse", new {}, 409);
        await Call(c, $"../financial-installments/{FirstDue(credit)}/settle", new { accountId });
        Assert.Equal("80.00", await Current(c, accountId));
    }

    [Fact]
    public async Task FinancePartialReplayAndReversal()
    {
        using var c = await Shop("860012340001");
        var accountId = await AccountFor(c);
        var title = await Call(c, "../financial-titles", new { kind = "receivable", description = "Serviço", totalAmount = 1000 }, 201);
        var part = FirstDue(title);
        var path = $"../financial-installments/{part}/settle";
        var body = new { accountId, id = Ids.New(), amount = 400 };
        var calls = await Task.WhenAll(c.PostAsJsonAsync(path, body), c.PostAsJsonAsync(path, body));
        Assert.All(calls, r => r.EnsureSuccessStatusCode());
        Assert.Equal("400.00", await Current(c, accountId));
        await Call(c, path, body with { amount = 300 }, 409);
        await Call(c, path, new { accountId, amount = 300 });
        Assert.Equal("paid", Value(await Call(c, path, new { accountId, amount = 300 }), "status"));
        var tx = (await Call(c, $"../financial-transactions?installmentId={part}"))[0];
        var reverse = $"../financial-transactions/{Id(tx)}/reverse";
        var key = new { id = Ids.New() };
        Assert.Equal(Id(await Call(c, reverse, key)), Id(await Call(c, reverse, key)));
        await Call(c, reverse, new {}, 409);
        Assert.Equal("700.00", await Current(c, accountId));
        var read = await Call(c, "../financial-titles/" + Id(title));
        Assert.Equal("partial", Value(read, "status"));
        Assert.Equal("300.00", Value(read, "remaining"));
        var flow = await Call(c, "../reports/cash-flow");
        Assert.Equal("700.00", Value(flow, "realizedNet"));
        Assert.Equal("300.00", Value(flow, "projectedNet"));
        Assert.Equal("1000.00", Value(await Call(c, "../reports/dre"), "result"));
    }

    [Fact]
    public async Task FinanceBatchRollbackChargesAndDimensions()
    {
        using var c = await Shop("860012340002");
        var accountId = await AccountFor(c, openingBalance: 2000);
        var categoryId = await Create(c, "financial-categories", new { name = "Luz", kind = "expense", code = "2" });
        var costCenterId = await Create(c, "cost-centers", new { name = "Oficina" });
        var input = new { kind = "payable", categoryId, costCenterId, description = "Consumo", totalAmount = 1000 };
        await Call(c, "../financial-titles", input with { kind = "receivable" }, 422);
        var a = FirstDue(await Call(c, "../financial-titles", input, 201));
        var b = FirstDue(await Call(c, "../financial-titles", input with { totalAmount = 100 }, 201));
        var batch = "../financial-installments/settle-batch";
        await Call(c, batch, new { accountId, items = new[] { new { installmentId = a, amount = 500 },
            new { installmentId = b, amount = 101 } } }, 422);
        Assert.Equal("2000.00", await Current(c, accountId));
        await Call(c, batch, new { accountId, items = new object[] {
            new { installmentId = a, interest = 30, fine = 20, discount = 10 }, new { installmentId = b, fee = 2 } } });
        Assert.Equal("858.00", await Current(c, accountId));
        Assert.Equal("-1142.00", Value(await Call(c, "../reports/dre"), "result"));
        var statement = await Call(c, $"../financial-accounts/{accountId}/statement");
        Assert.Equal("1142.00", Value(statement, "debits"));
        Assert.Equal("858.00", Value(statement, "closingBalance"));
    }

    [Fact]
    public async Task FinanceTransferBothSidesAndIsolation()
    {
        using var c = await Shop("860012340003");
        using var other = await Shop("860012340004");
        var fromAccountId = await AccountFor(c, openingBalance: 500);
        var toAccountId = await AccountFor(c);
        var input = new { fromAccountId, toAccountId, amount = 200, id = Ids.New() };
        await Call(other, "../financial-transfers", input, 404);
        var transfer = await Create(c, "financial-transfers", input);
        await Call(c, "../financial-transfers", input);
        Assert.Equal("300.00", await Current(c, fromAccountId));
        Assert.Equal("200.00", await Current(c, toAccountId));
        Assert.Equal("0.00", Value(await Call(c, "../reports/dre"), "result"));
        Assert.Equal("500.00", Value(await Call(c, "../reports/cash-flow"), "closingBalance"));
        Assert.Single((await Call(c, "../financial-transfers")).EnumerateArray());
        Assert.Empty((await Call(other, "../financial-transactions")).EnumerateArray());
        (await c.DeleteAsync("../financial-transfers/" + transfer)).EnsureSuccessStatusCode();
        Assert.Equal("500.00", await Current(c, fromAccountId));
        Assert.Equal("0.00", await Current(c, toAccountId));
        await using var q = db.Source.CreateCommand("""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='finance' AND c.relkind='r' AND c.relrowsecurity AND c.relforcerowsecurity
            """);
        Assert.Equal(8L, await q.ExecuteScalarAsync());
        await using var hidden = db.Source.CreateCommand("SELECT count(*) FROM finance.cash_entry");
        Assert.Equal(0L, await hidden.ExecuteScalarAsync());
    }

    [Fact]
    public async Task FinancePurchaseRequiresSettlementReversalBeforeCancel()
    {
        using var c = await Shop("860012340005");
        var (warehouseId, productId) = await StockItem(c);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var accountId = await AccountFor(c, storeId, 100);
        var supplierId = await Supplier(c);
        var receipt = await Create(c, "purchase-receipts", new { warehouseId, supplierId,
            items = new[] { new { productId, quantity = 10, unitCost = 5 } } });
        var path = "../purchase-receipts/" + receipt;
        await Call(c, path + "/confirm", new {});
        var part = FirstDue(await Call(c, "../financial-titles/" + receipt));
        await Call(c, $"../financial-installments/{part}/settle", new { accountId, amount = 10 });
        Assert.Equal("90.00", await Current(c, accountId));
        await Call(c, path + "/cancel", new {}, 409);
        Assert.Equal("10.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        var tx = Id((await Call(c, "../financial-transactions"))[0]);
        await Call(c, $"../financial-transactions/{tx}/reverse", new {});
        await Call(c, path + "/cancel", new {});
        Assert.Equal("100.00", await Current(c, accountId));
        Assert.Equal("0.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
    }

    [Fact]
    public async Task FinanceOfxRepeatConflictMatchAndRelease()
    {
        using var c = await Shop("860012340006");
        var accountId = await AccountFor(c);
        var ofx = "<OFX><STMTRS><CURDEF>BRL<STMTTRN><DTPOSTED>20261217<TRNAMT>45.10<FITID>123</STMTTRN></STMTRS></OFX>";
        var path = "../bank-statements/import-ofx";
        Assert.Equal(1, (await Call(c, path, new { accountId, ofx })).GetProperty("imported").GetInt32());
        Assert.Equal(1, (await Call(c, path, new { accountId, ofx })).GetProperty("duplicates").GetInt32());
        await Call(c, path, new { accountId, ofx = ofx.Replace("45.10","45.11") }, 409);
        Assert.Equal("0.00", await Current(c, accountId));
        var line = Id((await Call(c, "../bank-statements"))[0]);
        var transactionId = await Create(c, "financial-transactions", new { accountId, direction = "credit", amount = 45.10m, description = "Teste" });
        var url = $"../bank-statements/{line}/reconcile";
        await Call(c, url, new { transactionId });
        var reverse = $"../financial-transactions/{transactionId}/reverse";
        await Call(c, reverse, new {}, 409);
        await Call(c, url, new { transactionId = (Guid?)null });
        await Call(c, reverse, new {});
        Assert.Equal("0.00", await Current(c, accountId));
    }
}
