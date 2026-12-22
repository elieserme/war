using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Creates a settlement account for the specified store.</summary>
    private static Task<Guid> AccountFor(HttpClient c, Guid? storeId = null, decimal openingBalance = 0) =>
        Create(c, "financial-accounts", new { storeId, openingBalance, kind = "checking", name = "Banco" });

    /// <summary>Reads the current balance for reconciliation assertions.</summary>
    private static async Task<string> Current(HttpClient c, Guid id) =>
        Value(await Call(c, "../financial-accounts/" + id), "currentBalance");

    /// <summary>Selects the first installment ID from a title response.</summary>
    private static Guid FirstDue(JsonElement title) => Id(title.GetProperty("installments")[0]);

    /// <summary>Checks a separate open-period adjustment while retaining the original offline date.</summary>
    [Fact]
    public async Task ApprovedLateSalePostsOnceInOpenPeriodWithoutReopeningOrChangingOriginalDate()
    {
        using var owner = await Shop("860012340093");
        var (storeId,cash,method,session) = await Register(owner);
        var (warehouse,productId) = await StockItem(owner);
        await Adjust(owner,warehouse,productId,2,4);
        var sellerId = Id((await Call(owner,"me")).GetProperty("user"));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"America/Sao_Paulo"));
        var original = today.AddMonths(-1);
        var previous = $"../ledger/periods/{original:yyyy-MM}";
        await Call(owner,previous+"/close",new { id=Ids.New(),expectedRevision=0,reason="Reviewed" });
        var sale = new { id=Ids.New(),storeId,complete=true,channel="mobile",provisionalCode="M015-000105",
            offlineAt=new DateTimeOffset(original.ToDateTime(new TimeOnly(15,0)),TimeSpan.Zero),
            items=new[] { new { productId,quantity=1,unitPrice=20 } },
            payments=new[] { new { paymentMethodId=method,amount=20 } } };
        const string sales = "../sales-orders";
        const string approve = "../ledger/late-sales/approve";
        Assert.Equal("period_closed",Value(await Call(owner,sales,sale,409),"code"));
        var approval = new { id=Ids.New(),sellerId,sale,amount=20,postingDate=today,
            expectedRevision=0,reason="Reviewed late cash",cashAccountId=cash };
        var sellerRole = (await Call(owner,"../roles")).EnumerateArray().Single(r => Value(r,"code") == "seller");
        var email = Email("no-accounting");
        await Create(owner,"users/invitations",new { email,roleIds=new[] { Id(sellerRole) } });
        using var seller = Client();
        Use(seller,await Call(seller,"invitations/"+await Link(email,"invite")+"/accept",new { name="Seller",password=Password }));
        await Call(seller,approve,approval,403);
        await Call(seller,"../ledger/late-sales/"+sale.id,status:403);
        await Call(owner,approve,approval with { amount=19 },422);
        await Call(owner,approve,approval);
        await Call(owner,approve,approval);
        await Call(owner,approve,approval with { reason="Changed" },409);
        await Call(owner,sales,sale with { provisionalCode="M015-000106" },409);
        Assert.Equal("50.00",await Current(owner,cash));
        var posted = await Call(owner,sales,sale,201);
        Assert.Equal(original.ToString("yyyy-MM-dd"),Value(posted,"issueDate"));
        Assert.Equal(sale.id,Id(await Call(owner,sales,sale)));
        Assert.Equal("70.00",await Current(owner,cash));
        Assert.Equal("50.00",Value(await Call(owner,$"../cash-sessions/{session}/summary"),"expected"));
        Assert.Equal("1.0000",Value(await Balance(owner,warehouse,productId),"quantity"));
        Assert.True(Assert.Single((await Call(owner,previous)).EnumerateArray()).GetProperty("closed").GetBoolean());
        var title = Assert.Single((await Call(owner,"../financial-titles?sourceType=sales_order")).EnumerateArray());
        Assert.Equal(original.ToString("yyyy-MM-dd"),Value(title,"issueDate"));
        Assert.Equal(today.ToString("yyyy-MM-dd"),Value(title,"competenceDate"));
        Assert.Equal("16.00",Value(await Call(owner,"../reports/dre"),"result"));
        Assert.Equal("0.00",Value(await Call(owner,$"../reports/dre?dateFrom={original:yyyy-MM-dd}&dateTo={original:yyyy-MM-dd}"),"result"));
        Assert.Single((await Call(owner,"../ledger/late-sales/"+sale.id)).EnumerateArray());
        await Call(owner,approve,approval with { id=Ids.New(),expectedRevision=1 },409);
    }

    /// <summary>Races period closure with posting and checks rollback of blocked work.</summary>
    [Fact]
    public async Task FinancePeriodSerializesClosingAndRollsBackOfflinePosting()
    {
        using var c = await Shop("860012340091");
        var (storeId, cash, method, _) = await Register(c);
        var (warehouse, productId) = await StockItem(c);
        await Adjust(c,warehouse,productId,2,4);
        var offlineAt = DateTimeOffset.UtcNow;
        var month = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(offlineAt,"America/Sao_Paulo").ToString("yyyy-MM");
        var path = "../ledger/periods/" + month;
        var close = new { id = Ids.New(), expectedRevision = 0, reason = "Reviewed" };
        var concurrent = await Task.WhenAll(c.PostAsJsonAsync(path+"/close", close),
            c.PostAsJsonAsync(path+"/close", close with { id = Ids.New() }));
        Assert.Equal(new[] { 200,409 }, concurrent.Select(x => (int)x.StatusCode).Order());
        var first = Assert.Single((await Call(c,path)).EnumerateArray());
        var key = close with { id = Id(first) };
        await Call(c,path+"/close",key);
        var input = new { id = Ids.New(), storeId, channel = "mobile", offlineAt, complete = true,
            items = new[] { new { productId,quantity = 1,unitPrice = 20 } },
            payments = new[] { new { paymentMethodId = method, amount = 20 } } };
        const string sales = "../sales-orders";
        Assert.Equal("period_closed",Value(await Call(c,sales,input,409),"code"));
        await Call(c,sales+"/"+input.id,status:404);
        Assert.Equal("2.0000",Value(await Balance(c,warehouse,productId),"quantity"));
        Assert.Equal("50.00",await Current(c,cash));
        Assert.Empty((await Call(c,"../financial-installments?sourceType=sales_order")).EnumerateArray());
        using var other = await Shop("860012340092");
        Assert.Empty((await Call(other,path)).EnumerateArray());
        var reopen = new { id = Ids.New(), expectedRevision = 1, reason = "Late sale reconciled" };
        await Call(c,path+"/reopen",reopen with { reason = " " },422);
        await Call(c,path+"/reopen",reopen with { expectedRevision = 0 },409);
        await Call(c,path+"/reopen",reopen);
        await Call(c,path+"/close",key);
        Assert.Equal(2,(await Call(c,path)).GetArrayLength());
        await Call(c,sales,input,201);
        await Call(c,path+"/close",close with { id = Ids.New(), expectedRevision = 2 });
        Assert.Equal(input.id,Id(await Call(c,sales,input)));
        Assert.Equal("1.0000",Value(await Balance(c,warehouse,productId),"quantity"));
        Assert.Equal("70.00",await Current(c,cash));
        Assert.Equal("16.00",Value(await Call(c,"../reports/dre"),"result"));
    }

    /// <summary>Checks partial settlement retries and compensating entries.</summary>
    [Fact]
    public async Task FinancePartialReplayAndReversal()
    {
        using var c = await Shop("860012340001");
        var paymentDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        var accountId = await Create(c, "financial-accounts", new { openingDate = paymentDate, kind = "checking", name = "Banco" });
        var title = await Call(c, "../financial-titles", new { kind = "receivable", description = "Serviço", totalAmount = 1000 }, 201);
        var part = FirstDue(title);
        var path = $"../financial-installments/{part}/settle";
        var body = new { accountId, id = Ids.New(), amount = 400, paymentDate, expectedRemaining = "1000.00" };
        var calls = await Task.WhenAll(c.PostAsJsonAsync(path, body), c.PostAsJsonAsync(path, body));
        Assert.All(calls, r => r.EnsureSuccessStatusCode());
        Assert.Equal("400.00", await Current(c, accountId));
        await Call(c, path, body with { amount = 300 }, 409);
        await Call(c, path, body with { id = Ids.New() }, 409);
        var entries = await Call(c, $"../financial-transactions?installmentId={part}");
        Assert.Equal(1, entries.GetArrayLength());
        Assert.Equal(paymentDate.ToString("yyyy-MM-dd"), Value(entries[0], "transactionDate"));
        await Call(c, path, new { accountId, amount = 300 });
        Assert.Equal("paid", Value(await Call(c, path, new { accountId, amount = 300 }), "status"));
        var tx = (await Call(c, $"../financial-transactions?installmentId={part}"))[0];
        var reverse = $"../financial-transactions/{Id(tx)}/reverse";
        var key = new { id = Ids.New() };
        Assert.Equal(Id(await Call(c, reverse, key)), Id(await Call(c, reverse, key)));
        await Call(c, reverse, new {}, 409);
        var statement = await Call(c, $"../financial-accounts/{accountId}/statement?dateFrom={paymentDate:yyyy-MM-dd}");
        Assert.Equal(Id(tx), statement.GetProperty("reversedTransactionIds")[0].GetGuid());
        Assert.Equal("700.00", await Current(c, accountId));
        var read = await Call(c, "../financial-titles/" + Id(title));
        Assert.Equal("partial", Value(read, "status"));
        Assert.Equal("300.00", Value(read, "remaining"));
        var flow = await Call(c, "../reports/cash-flow");
        Assert.Equal("700.00", Value(flow, "realizedNet"));
        Assert.Equal("300.00", Value(flow, "projectedNet"));
        Assert.Equal("1000.00", Value(await Call(c, "../reports/dre"), "result"));
    }

    /// <summary>Verifies atomic settlement batches including charges and accounting dimensions.</summary>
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
        var request = new { id = Ids.New(), accountId, items = new object[] {
            new { installmentId = a, interest = 30, fine = 20, discount = 10, expectedRemaining = "1000.00" },
            new { installmentId = b, fee = 2, expectedRemaining = "100.00" } } };
        await Call(c, batch, request with { items = new object[] { request.items[0],
            new { installmentId = b, fee = 2, expectedRemaining = "101.00" } } }, 409);
        Assert.Equal("2000.00", await Current(c, accountId));
        await Call(c, batch, request);
        await Call(c, batch, request);
        Assert.Equal("858.00", await Current(c, accountId));
        Assert.Equal("-1142.00", Value(await Call(c, "../reports/dre"), "result"));
        var statement = await Call(c, $"../financial-accounts/{accountId}/statement");
        Assert.Equal("1142.00", Value(statement, "debits"));
        Assert.Equal("858.00", Value(statement, "closingBalance"));
    }

    /// <summary>Checks linked transfer postings and rejection of out-of-scope accounts.</summary>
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

    /// <summary>Requires reversal of a settled purchase before commercial cancellation.</summary>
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

    /// <summary>Checks statement import deduplication, conflicting records and reconciliation release.</summary>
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
