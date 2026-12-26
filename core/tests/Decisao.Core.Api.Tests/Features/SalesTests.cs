using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Sales, their stock and money, and the cash sessions (04 §8, §11.1, §11.3, §11.6)</summary>
[Collection("api")]
public sealed partial class SalesTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private Task<Reply> Action(string path, Session o) => Api.Post(path, new RawJson("null"), o);

    /// <summary>A product with 10 in the default warehouse at cost 4</summary>
    private async Task<string> Stocked(Session o, string sku, string price)
    {
        var id = await Api.Create(o, "/v1/products", new
        {
            sku, name = "Produto " + sku, unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"), salePrice = price,
        });
        var warehouse = (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse, reason = "initial", items = new[] { new { productId = id, quantity = "10", unitCost = "4" } },
        }, o)).Expect(201);
        return id;
    }

    private async Task<string> Method(Session o, string kind) => (await Api.Get("/v1/payment-methods?kind=" + kind, o)).Expect(200)[0].S("id");

    private async Task<string> CashAccount(Session o) =>
        (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("financialAccountId");

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private async Task<string> OpenCash(Session o, string opening) => (await Api.Post("/v1/cash-sessions/open", new
    {
        storeId = await Store(o), financialAccountId = await CashAccount(o), openingAmount = opening,
    }, o)).Expect(201).S("id");

    /// <summary>A sale of the first store with these items, to add fields to</summary>
    private async Task<JsonObject> Sale(Session o, params object[] items) => new()
    {
        ["storeId"] = await Store(o), ["items"] = System.Text.Json.JsonSerializer.SerializeToNode(items),
    };

    private static JsonNode Payments(params object[] payments) => System.Text.Json.JsonSerializer.SerializeToNode(payments)!;

    private async Task<string> Available(Session o, string product) =>
        (await Api.Get("/v1/stock/balances?productId=" + product, o)).Expect(200)[0].S("available");

    private async Task<string> Balance(Session o, string account) =>
        (await Api.Get("/v1/financial-accounts/" + account, o)).Expect(200).S("currentBalance");

    [Theory]
    [InlineData("180.35", "cento e oitenta reais e trinta e cinco centavos")]
    [InlineData("1", "um real")]
    [InlineData("0.01", "um centavo")]
    [InlineData("0", "zero reais")]
    [InlineData("1000000", "um milhão de reais")]
    [InlineData("1000100", "um milhão e cem reais")]
    [InlineData("2345.67", "dois mil, trezentos e quarenta e cinco reais e sessenta e sete centavos")]
    [InlineData("1200", "mil e duzentos reais")]
    [InlineData("3000000000000", "três trilhões de reais")]
    [InlineData("9000000000000000000", "nove quintilhões de reais")]
    public void AmountsAreWrittenInWords(string amount, string words) =>
        Assert.Equal(words, InWords.Of(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public async Task AQuickSaleTakesTheStockAndTheMoney()
    {
        var o = await Api.SignUp("Loja A");
        string a = await Stocked(o, "A", "19.90"), b = await Stocked(o, "B", "149");
        var body = await Sale(o, new { productId = a, quantity = "2" }, new { productId = b, quantity = "1", discountPercent = "5" });
        body["channel"] = "mobile";
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(o, "pix"), amount = "100.00" },
            new { paymentMethodId = await Method(o, "cash"), amount = "81.35", receivedAmount = "100" });
        // Cash needs the operator's open session
        (await Api.Post("/v1/sales-orders", body, o)).Problem(409, "cash_session_required");
        var session = await OpenCash(o, "50");
        // 2 × 19.90 + 149 − 7.45 = 181.35
        var id = await Api.Create(o, "/v1/sales-orders", body);
        var sale = (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200);
        Assert.Equal("PV-000001", sale.S("code"));
        Assert.Equal("completed", sale.S("status"));
        Assert.Equal("188.80", sale.S("subtotal"));
        Assert.Equal("7.45", sale.S("discountAmount"));
        Assert.Equal("181.35", sale.S("total"));
        Assert.Equal("18.65", sale.S("changeAmount"));
        Assert.Equal("12.00", sale.S("totalCost"));
        Assert.Equal(session, sale.S("cashSessionId"));
        Assert.Equal("4.0000", sale["items"]![0].S("unitCost"));
        Assert.False(sale.AsObject().ContainsKey("complete"), "complete in the answer");
        Assert.Equal("8.0000", await Available(o, a));
        // Each payment is a receivable already paid in its account
        Assert.Equal(["paid", "paid"], (await Api.Get("/v1/financial-installments?sourceType=sales_order", o)).Expect(200).All("status"));
        var summary = (await Api.Get($"/v1/cash-sessions/{session}/summary", o)).Expect(200);
        Assert.Equal("81.35", summary.S("cashSales"));
        Assert.Equal("131.35", summary.S("expected"));
        Assert.Equal(["cash", "pix"], summary["methods"].All("kind"));
    }

    [Fact]
    public async Task PreviewAndReceiptMatchTheSavedOrderAfterRoundingEachDiscount()
    {
        var owner = await Api.SignUp("Loja A");
        var productId = await Stocked(owner, "A", "10.10");
        var body = await Sale(owner, new { productId, quantity = "1", discountPercent = "5" });
        body["discountPercent"] = "10";
        body["freightAmount"] = "1.22";
        body["otherAmount"] = "0.01";
        body["payments"] = Payments(new { paymentMethodId = await Method(owner, "pix"), amount = "9.86" });

        var preview = (await Api.Post("/v1/sales-orders/calculate", body, owner)).Expect(200);
        Assert.Equal("0.51", preview.S("items.0.discountAmount"));
        Assert.Equal("0.96", preview.S("items.0.apportionedDiscount"));
        Assert.Equal("9.86", preview.S("total"));
        Assert.Empty((await Api.Get("/v1/sales-orders", owner)).Expect(200).AsArray());

        var id = await Api.Create(owner, "/v1/sales-orders", body);
        var receipt = (await Api.Get($"/v1/sales-orders/{id}/print", owner)).Expect(200);
        foreach (var field in new[] { "subtotal", "generalDiscountAmount", "discountAmount", "total", "items.0.total" })
            Assert.Equal(preview.S(field), receipt.S("order." + field));
        Assert.Equal("9.86", receipt.S("payments.0.amount"));
        Assert.False(string.IsNullOrWhiteSpace(receipt.S("payments.0.method")));
        Assert.Null(receipt["nfce"]);
    }

    [Fact]
    public async Task TheGeneralDiscountIsApportionedAndLimited()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        string a = await Stocked(o, "A", "10"), b = await Stocked(o, "B", "30");
        var body = await Sale(o, new { productId = a, quantity = "1" }, new { productId = b, quantity = "1" });
        body["generalDiscountAmount"] = "3.33";
        var calculated = (await Api.Post("/v1/sales-orders/calculate", body, o)).Expect(200);
        Assert.Equal("36.67", calculated.S("total"));
        Assert.Equal(["0.83", "2.50"], calculated["items"].All("apportionedDiscount"));
        Assert.Equal(["UN", "UN"], calculated["items"].All("unitCode"));
        // Above 10% needs sales.discount_override
        body["generalDiscountAmount"] = "5";
        (await Api.Post("/v1/sales-orders", body, seller)).Problem(403, "discount_requires_approval");
        var id = await Api.Create(o, "/v1/sales-orders", body);
        Assert.Equal(o.Auth.S("user.id"), (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("approvedDiscountBy"));
    }

    [Fact]
    public async Task AConfirmedSaleReservesTheStock()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "10");
        var id = await Api.Create(o, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "4" }));
        var quote = (await Action($"/v1/sales-orders/{id}/quote", o)).Expect(200);
        Assert.Equal("quote", quote.S("status"));
        Assert.Equal(System.Text.Json.JsonValueKind.String, quote["validUntil"]!.GetValueKind());
        Assert.Equal("confirmed", (await Action($"/v1/sales-orders/{id}/confirm", o)).Expect(200).S("status"));
        Assert.Equal("6.0000", await Available(o, a));
        // Changing the items moves the reservation; more than available is refused
        (await Api.Put("/v1/sales-orders/" + id, await Sale(o, new { productId = a, quantity = "11" }), o)).Problem(409, "insufficient_stock");
        (await Api.Put("/v1/sales-orders/" + id, await Sale(o, new { productId = a, quantity = "7" }), o)).Expect(204);
        Assert.Equal("3.0000", await Available(o, a));
        Assert.Equal("cancelled", (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Desistiu" }, o)).Expect(200).S("status"));
        Assert.Equal("10.0000", await Available(o, a));
        (await Action($"/v1/sales-orders/{id}/confirm", o)).Expect(409);
    }

    [Fact]
    public async Task StoreCreditMakesAnOpenReceivable()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "100");
        var body = await Sale(o, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(o, "store_credit"), amount = "100", installments = 3 });
        (await Api.Post("/v1/sales-orders", body, o)).Invalid("customerId");
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Maria" });
        body["customerId"] = customer;
        var id = await Api.Create(o, "/v1/sales-orders", body);
        Assert.Equal("Maria", (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("customerName"));
        var installments = (await Api.Get("/v1/financial-installments?partnerId=" + customer, o)).Expect(200);
        Assert.Equal(["33.34", "33.33", "33.33"], installments.All("amount"));
        Assert.Equal(["open", "open", "open"], installments.All("status"));
        // Once a part is paid, the sale is only cancelled after reversing it
        (await Api.Post($"/v1/financial-installments/{installments[0].S("id")}/settle", new { accountId = await CashAccount(o) }, o)).Expect(200);
        (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Devolução" }, o)).Problem(409, "title_has_settlements");
    }

    [Fact]
    public async Task CancellingACompletedSaleUndoesIt()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "50");
        await OpenCash(o, "0");
        var body = await Sale(o, new { productId = a, quantity = "2" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(o, "cash"), amount = "100" });
        var id = await Api.Create(o, "/v1/sales-orders", body);
        var account = await CashAccount(o);
        Assert.Equal("100.00", await Balance(o, account));
        var cancelled = (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Devolução" }, o)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("Devolução", cancelled.S("cancelReason"));
        Assert.Equal("10.0000", await Available(o, a));
        Assert.Equal("0.00", await Balance(o, account));
        Assert.Equal(["cancelled"], (await Api.Get("/v1/financial-titles?sourceType=sales_order", o)).Expect(200).All("status"));
        Assert.Equal(["sale_return", "sale"], (await Api.Get("/v1/stock/movements?sourceId=" + id, o)).Expect(200).All("reason"));
    }

    [Fact]
    public async Task ASaleIsCompletedByItsAction()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "25");
        var id = await Api.Create(o, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "2" }));
        (await Action($"/v1/sales-orders/{id}/confirm", o)).Expect(200);
        var pix = await Method(o, "pix");
        var path = $"/v1/sales-orders/{id}/complete";
        (await Api.Post(path, new { payments = new[] { new { paymentMethodId = pix, amount = "49" } } }, o)).Invalid("payments");
        (await Api.Post(path, new { }, o)).Invalid("payments");
        var completed = (await Api.Post(path, new { payments = new[] { new { paymentMethodId = pix, amount = "50" } } }, o)).Expect(200);
        Assert.Equal("completed", completed.S("status"));
        Assert.Equal("50.00", completed.S("paidAmount"));
        Assert.Single(completed["payments"]!.AsArray());
        // The reservation became the exit
        var balances = (await Api.Get("/v1/stock/balances?productId=" + a, o)).Expect(200);
        Assert.Equal("8.0000", balances[0].S("quantity"));
        Assert.Equal("8.0000", balances[0].S("available"));
        (await Action(path, o)).Problem(409, "invalid_status");
        (await Api.Delete("/v1/sales-orders/" + id, o)).Problem(409, "invalid_status");
    }

    [Fact]
    public async Task TheCashIsClosedWithTheDifference()
    {
        var o = await Api.SignUp("Loja A");
        var sl = await Api.Member(o, "seller");
        var a = await Stocked(o, "A", "30");
        var session = await OpenCash(sl, "100");
        var store = await Store(sl);
        (await Api.Post("/v1/cash-sessions/open", new { storeId = store, financialAccountId = await CashAccount(sl) }, sl))
            .Problem(409, "cash_session_open");
        Assert.Equal(session, (await Api.Get("/v1/cash-sessions/current?storeId=" + store, sl)).Expect(200).S("id"));
        var body = await Sale(sl, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(sl, "cash"), amount = "30", receivedAmount = "50" });
        await Api.Create(sl, "/v1/sales-orders", body);
        var supply = (await Api.Post($"/v1/cash-sessions/{session}/supply", new { amount = "20", description = "Troco" }, sl)).Expect(200);
        Assert.Equal("cash_supply", supply.S("kind"));
        Assert.Equal("Suprimento: Troco", supply.S("description"));
        var withdrawal = (await Api.Post($"/v1/cash-sessions/{session}/withdrawal", new { amount = "40" }, sl)).Expect(200);
        Assert.Equal("cash_withdrawal", withdrawal.S("kind"));
        Assert.Equal("Sangria", withdrawal.S("description"));
        // 100 + 30 + 20 − 40 = 110; counted 108
        var closed = (await Api.Post($"/v1/cash-sessions/{session}/close", new { closingAmountDeclared = "108" }, sl)).Expect(200);
        Assert.Equal("closed", closed.S("status"));
        Assert.Equal("110.00", closed.S("closingAmountExpected"));
        Assert.Equal("-2.00", closed.S("difference"));
        Assert.Equal("30.00", closed["closingSummary"]![0].S("amount"));
        var adjustments = (await Api.Get($"/v1/financial-transactions?cashSessionId={session}&kind=cash_closing_adjustment", o)).Expect(200);
        Assert.Equal(["debit"], adjustments.All("direction"));
        (await Api.Get("/v1/cash-sessions/current?storeId=" + store, sl)).Expect(404);
        (await Api.Post($"/v1/cash-sessions/{session}/close", new { closingAmountDeclared = "1" }, sl)).Problem(409, "invalid_status");
        // The owner sees every session; another operator only theirs
        Assert.Equal([session], (await Api.Get("/v1/cash-sessions", o)).Expect(200).All("id"));
        var other = await Api.Member(o, "seller");
        Assert.Empty((await Api.Get("/v1/cash-sessions", other)).Expect(200).AsArray());
        (await Api.Get("/v1/cash-sessions/" + session, other)).Expect(404);
    }

    [Fact]
    public async Task ASellerSeesOnlyTheirSales()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var a = await Stocked(o, "A", "10");
        var mine = await Api.Create(seller, "/v1/sales-orders", await Sale(seller, new { productId = a, quantity = "1" }));
        var others = await Api.Create(o, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "1" }));
        Assert.Equal([mine], (await Api.Get("/v1/sales-orders", seller)).Expect(200).All("id"));
        (await Api.Get("/v1/sales-orders/" + others, seller)).Expect(404);
        (await Action($"/v1/sales-orders/{others}/quote", seller)).Expect(404);
        (await Action($"/v1/sales-orders/{others}/review", seller)).Expect(404);
        (await Api.Get($"/v1/sales-orders/{others}/print", seller)).Expect(404);
        (await Action($"/v1/sales-orders/{mine}/review", seller)).Expect(200);
        Assert.Equal("null", (await Api.Get("/v1/sales-orders/" + mine, seller)).Expect(200).S("totalCost"));
        Assert.Equal(2, (await Api.Get("/v1/sales-orders", o)).Expect(200).AsArray().Count);
    }

    [Fact]
    public async Task ASaleIsDuplicatedAndPrinted()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "90.25");
        var id = await Api.Create(o, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "2", unitPrice = "90" }));
        var duplicate = await Action($"/v1/sales-orders/{id}/duplicate", o);
        Assert.Contains("/v1/sales-orders/", duplicate.Header("Location"));
        var copied = duplicate.Expect(201);
        Assert.Equal("draft", copied.S("status"));
        Assert.Equal("PV-000002", copied.S("code"));
        var copy = copied.S("id");
        Assert.Equal("90.25", (await Api.Get("/v1/sales-orders/" + copy, o)).Expect(200)["items"]![0].S("unitPrice"));
        var print = (await Api.Get($"/v1/sales-orders/{copy}/print", o)).Expect(200);
        Assert.Equal(o.CompanyId, print.S("company.document"));
        Assert.Equal("Consumidor final", print.S("customer.name"));
        Assert.Equal("cento e oitenta reais e cinquenta centavos", print.S("totalInWords"));
        Assert.Equal("PV-000002", print.S("order.code"));
    }

    [Fact]
    public async Task ACardFeeIsAnExpense()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "200");
        var card = await Method(o, "credit_card");
        var method = (await Api.Get("/v1/payment-methods/" + card, o)).Expect(200);
        method["feePercent"] = "3.5";
        (await Api.Put("/v1/payment-methods/" + card, method, o)).Expect(204);
        var body = await Sale(o, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = card, amount = "200", installments = 3 });
        var id = await Api.Create(o, "/v1/sales-orders", body);
        var account = method.S("financialAccountId");
        var transactions = (await Api.Get("/v1/financial-transactions?accountId=" + account, o)).Expect(200);
        Assert.Equal(["fee", "settlement"], transactions.All("kind"));
        Assert.Equal("7.00", transactions[0].S("amount"));
        Assert.Equal("193.00", await Balance(o, account));
        var titles = (await Api.Get($"/v1/financial-titles?sourceType=sales_order&sourceId={id}", o)).Expect(200);
        Assert.Equal("paid", titles[0].S("status"));
        var installment = Assert.Single(titles[0]!["installments"]!.AsArray());
        Assert.Equal("paid", installment.S("status"));
        Assert.Equal("7.00", installment.S("feeAmount"));
        Assert.All(transactions.AsArray(), entry => Assert.Equal(installment.S("id"), entry.S("installmentId")));
        // Cancelling reverses the settlement and the fee
        (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Erro" }, o)).Expect(200);
        Assert.Equal("0.00", await Balance(o, account));
    }

    [Fact]
    public async Task AQuotePastItsValidityExpires()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "10");
        var body = await Sale(o, new { productId = a, quantity = "1" });
        body["status"] = "quote";
        body["issueDate"] = "2026-01-01";
        var id = await Api.Create(o, "/v1/sales-orders", body);
        var quote = (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200);
        Assert.Equal("quote", quote.S("status"));
        Assert.Equal("2026-01-16", quote.S("validUntil"));
        (await Action($"/v1/sales-orders/{id}/confirm", o)).Problem(409, "quote_expired");
        using (var scope = Api.Services.CreateScope())
        {
            Assert.True(await SalesEndpoints.ExpireQuotesAsync(scope.ServiceProvider.GetRequiredService<DbSession>()) >= 1);
        }
        Assert.Equal("expired", (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("status"));
        Assert.Equal("cancelled", (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Venceu" }, o)).Expect(200).S("status"));
    }

    /// <summary>20 at once, above the write slots of the company: the others wait for a slot, and every one is sold</summary>
    [Fact]
    public async Task ParallelSalesGetGaplessNumbers()
    {
        var o = await Api.SignUp("Loja A");
        string[] products = [await Stocked(o, "A", "10"), await Stocked(o, "B", "10")];
        var pix = await Method(o, "pix");
        var store = await Store(o);
        var replies = await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Api.Post("/v1/sales-orders", new
        {
            storeId = store, complete = true, items = new[] { new { productId = products[n % 2], quantity = "1" } },
            payments = new[] { new { paymentMethodId = pix, amount = "10.00" } },
        }, o)));
        Assert.All(replies, r => r.Expect(201));
        Assert.Equal(Enumerable.Range(1, 20).Select(n => n.ToString()).ToList(),
            (await Api.Get("/v1/sales-orders?size=50&sort=number", o)).Expect(200).All("number"));
        foreach (var p in products)
        {
            Assert.Equal("0.0000", await Available(o, p));
        }
    }

    /// <summary>
    /// The settings of the company (02 §11): read by every active member, changed with
    /// settings.update, and applied to the discount limit and the quote
    /// </summary>
    [Fact]
    public async Task CompanySettingsChangeTheRules()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        const string path = "/v1/companies/current/settings";
        var defaults = (await Api.Get(path, seller)).Expect(200);
        Assert.Equal("10.00", defaults.S("maxDiscountPercentWithoutApproval"));
        Assert.Equal("15", defaults.S("quoteValidityDays"));
        Assert.Equal("90", defaults.S("defaultWarrantyDays"));
        (await Api.Put(path, new { quoteValidityDays = 30 }, seller)).Problem(403, "forbidden");
        (await Api.Put(path, new { quoteValidityDays = 0, maxDiscountPercentWithoutApproval = "101" }, o))
            .Invalid("quoteValidityDays", "maxDiscountPercentWithoutApproval");
        // Only what is sent changes
        var changed = (await Api.Put(path, new { maxDiscountPercentWithoutApproval = "20", defaultWarrantyDays = 30 }, o)).Expect(200);
        Assert.Equal("20.00", changed.S("maxDiscountPercentWithoutApproval"));
        Assert.Equal("15", changed.S("quoteValidityDays"));
        Assert.Equal("30", changed.S("defaultWarrantyDays"));
        // 15% is now within the limit; 25% still needs the approval
        var a = await Stocked(o, "A", "100");
        var body = await Sale(o, new { productId = a, quantity = "1" });
        body["generalDiscountAmount"] = "15";
        await Api.Create(seller, "/v1/sales-orders", body);
        body["generalDiscountAmount"] = "25";
        (await Api.Post("/v1/sales-orders", body, seller)).Problem(403, "discount_requires_approval");
        // A quote is valid for the days the company chose
        (await Api.Put(path, new { quoteValidityDays = 30 }, o)).Expect(200);
        var quote = await Sale(o, new { productId = a, quantity = "1" });
        quote["status"] = "quote";
        quote["issueDate"] = "2026-03-01";
        var id = await Api.Create(o, "/v1/sales-orders", quote);
        Assert.Equal("2026-03-31", (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("validUntil"));
    }

    /// <summary>
    /// allowNegativeStock and requireCashSession (02 §11): off and on by default, as before the
    /// settings; the company changes them
    /// </summary>
    [Fact]
    public async Task TheCompanyChoosesNegativeStockAndTheCashSession()
    {
        var o = await Api.SignUp("Loja A");
        const string path = "/v1/companies/current/settings";
        var defaults = (await Api.Get(path, o)).Expect(200);
        Assert.Equal("false", defaults.S("allowNegativeStock"));
        Assert.Equal("true", defaults.S("requireCashSession"));
        var a = await Stocked(o, "A", "10");
        var cash = await Method(o, "cash");
        async Task<JsonObject> Paid(string quantity, string amount)
        {
            var body = await Sale(o, new { productId = a, quantity });
            body["complete"] = true;
            body["payments"] = Payments(new { paymentMethodId = cash, amount });
            return body;
        }
        // Cash without an open session
        (await Api.Post("/v1/sales-orders", await Paid("1", "10.00"), o)).Problem(409, "cash_session_required");
        (await Api.Put(path, new { requireCashSession = false }, o)).Expect(200);
        var done = (await Api.Post("/v1/sales-orders", await Paid("1", "10.00"), o)).Expect(201);
        Assert.Null(done["cashSessionId"]);
        // 9 left: 12 is short, unless the company allows negative stock
        (await Api.Post("/v1/sales-orders", await Paid("12", "120.00"), o)).Problem(409, "insufficient_stock");
        var changed = (await Api.Put(path, new { allowNegativeStock = true }, o)).Expect(200);
        Assert.Equal("true", changed.S("allowNegativeStock"));
        Assert.Equal("false", changed.S("requireCashSession"));
        (await Api.Post("/v1/sales-orders", await Paid("12", "120.00"), o)).Expect(201);
        Assert.Equal("-3.0000", await Available(o, a));
    }

    /// <summary>The company's CNAE (the mask taken out) and site (https:// when typed without a scheme)</summary>
    [Fact]
    public async Task TheCompanyHasItsCnaeAndSite()
    {
        var o = await Api.SignUp("Loja A");
        var edited = (await Api.Put("/v1/companies/current", new
        {
            legalName = "Loja A Ltda", tradeName = "Loja Nova", cnae = "4751-2/01", website = "loja.com.br", municipalRegistration = " 123 ",
        }, o)).Expect(200);
        Assert.Equal("4751201", edited.S("cnae"));
        Assert.Equal("https://loja.com.br", edited.S("website"));
        Assert.Equal("123", edited.S("municipalRegistration"));
        (await Api.Put("/v1/companies/current", new { legalName = "L", tradeName = "L", cnae = "123" }, o)).Invalid("cnae");
        (await Api.Put("/v1/companies/current", new { legalName = "L", tradeName = "L", website = "ftp://x.com" }, o)).Invalid("website");
        (await Api.Put("/v1/companies/current", new { legalName = "L", tradeName = "L", website = "localhost" }, o)).Invalid("website");
    }

    /// <summary>
    /// A manager approves a seller's discount with their e-mail and password (04 §11.1): the token
    /// is for that seller in that company, and the sale records the manager
    /// </summary>
    [Fact]
    public async Task AManagerApprovesTheDiscount()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var manager = await Api.Member(o, "manager");
        var other = await Api.Member(o, "stock_keeper");
        var a = await Stocked(o, "A", "100");
        var body = await Sale(o, new { productId = a, quantity = "1" });
        body["generalDiscountAmount"] = "30";
        (await Api.Post("/v1/sales-orders", body, seller)).Problem(403, "discount_requires_approval");
        // A wrong password, an unknown e-mail or someone without the permission: denied, not a 401
        const string path = "/v1/auth/verify-approval";
        (await Api.Post(path, new { email = manager.Email, password = "errada-123" }, seller)).Problem(403, "approval_denied");
        (await Api.Post(path, new { email = "ninguem@example.com", password = TestApi.Password }, seller)).Problem(403, "approval_denied");
        (await Api.Post(path, new { email = other.Email, password = TestApi.Password }, seller)).Problem(403, "approval_denied");
        var approved = (await Api.Post(path, new { email = manager.Email, password = TestApi.Password }, seller)).Expect(200);
        Assert.Equal(manager.Auth.S("user.id"), approved.S("approvedBy"));
        body["approvalToken"] = approved.S("approvalToken");
        var id = await Api.Create(seller, "/v1/sales-orders", body);
        Assert.Equal(manager.Auth.S("user.id"), (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("approvedDiscountBy"));
        // The token is the seller's: another member cannot use it
        Assert.Equal(403, (await Api.Post("/v1/sales-orders", body, other)).Status);
        body["approvalToken"] = "garbage";
        (await Api.Post("/v1/sales-orders", body, seller)).Problem(403, "approval_invalid");
    }

    /// <summary>
    /// API-14: a unit price typed below the catalog price is a discount, so the seller cannot
    /// get around the approval by lowering the price instead of giving a discount
    /// </summary>
    [Fact]
    public async Task ALoweredUnitPriceCountsAsDiscount()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var a = await Stocked(o, "A", "100");
        // 5% below the catalog: within the limit
        await Api.Create(seller, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "1", unitPrice = "95" }));
        // 50% below the catalog, with no discount: needs sales.discount_override
        var cheap = await Sale(o, new { productId = a, quantity = "1", unitPrice = "50" });
        (await Api.Post("/v1/sales-orders", cheap, seller)).Problem(403, "discount_requires_approval");
        // A price above the catalog asks nothing
        await Api.Create(seller, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "1", unitPrice = "120" }));
        // The owner may, and the approval is recorded
        var id = await Api.Create(o, "/v1/sales-orders", cheap.DeepClone());
        Assert.Equal(o.Auth.S("user.id"), (await Api.Get("/v1/sales-orders/" + id, o)).Expect(200).S("approvedDiscountBy"));
        // A price raised after the sale was made does not block editing it
        var unit = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");
        (await Api.Put("/v1/products/" + a, new { sku = "A", name = "Produto A", unitId = unit, salePrice = "200" }, o)).Expect(204);
        var old = await Api.Create(seller, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "1" }));
        (await Api.Put("/v1/products/" + a, new { sku = "A", name = "Produto A", unitId = unit, salePrice = "300" }, o)).Expect(204);
        (await Api.Put("/v1/sales-orders/" + old, await Sale(o, new { productId = a, quantity = "2", unitPrice = "200" }), seller)).Expect(204);
    }

    [Fact]
    public async Task TheSalePrintsTheContractFilled()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Stocked(o, "A", "90.25");
        var id = await Api.Create(o, "/v1/sales-orders", await Sale(o, new { productId = a, quantity = "2", unitPrice = "90" }));
        var print = (await Api.Get($"/v1/sales-orders/{id}/print", o)).Expect(200);
        Assert.Equal("sale", print.S("contract.kind"));
        Assert.Equal("Contrato de compra e venda", print.S("contract.name"));
        var body = print.S("contract.body");
        foreach (var want in new[] { "**Consumidor final**", print.S("order.code"), "2 UN Produto A", "R$ 180,00", "cento e oitenta reais", "Loja A" })
        {
            Assert.Contains(want, body);
        }
        Assert.DoesNotContain("{{", body);

        const string templates = "/v1/contract-templates";
        var other = await Api.SignUp("Loja B");
        await Api.Create(other, templates, new { kind = "sale", name = "Outro", body = "Outra empresa" });
        var template = await Api.Create(o, templates, new { kind = "sale", name = "Termo A", body = "Venda {{venda.numero}}" });
        var path = $"/v1/sales-orders/{id}/print";
        var custom = (await Api.Get(path, o)).Expect(200);
        Assert.Equal("Termo A", custom.S("contract.name"));
        Assert.Equal("Venda " + print.S("order.code"), custom.S("contract.body"));
        (await Api.Delete($"{templates}/{template}", o)).Expect(204);
        Assert.Equal(print.S("contract.name"), (await Api.Get(path, o)).Expect(200).S("contract.name"));
        (await Api.Post($"{templates}/{template}/restore", new RawJson("null"), o)).Expect(200);
        Assert.Equal("Termo A", (await Api.Get(path, o)).Expect(200).S("contract.name"));
    }
}
