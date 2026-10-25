using System.Text.Json.Nodes;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Sales;

// Sales, their stock and money, and the cash sessions (04 §8, §11.1, §11.3, §11.6)
public sealed class SalesTest(ApiFactory factory) : ApiTest(factory)
{
    private async Task<string?> Available(Session owner, string product) =>
        (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("[0].available");

    [Fact]
    public async Task AQuickSaleTakesTheStockAndTheMoney()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "19.90");
        var b = await StockedProduct(owner, "B", "149");
        var body = await Sale(owner, new { productId = a, quantity = "2" }, new { productId = b, quantity = "1", discountPercent = "5" });
        body["channel"] = "mobile";
        body["complete"] = true;
        body["payments"] = new object[]
        {
            new { paymentMethodId = await Method(owner, "pix"), amount = "100.00" },
            new { paymentMethodId = await Method(owner, "cash"), amount = "81.35", receivedAmount = "100" },
        };
        // Cash needs the operator's open session
        (await Api.Post("/v1/sales-orders", body, owner)).Problem(409, "cash_session_required");
        var session = await OpenCash(owner, "50");
        // 2 × 19.90 + 149 − 7.45 = 181.35
        var id = await Create(owner, "/v1/sales-orders", body);
        var sale = (await Api.Get("/v1/sales-orders/" + id, owner)).Expect(200);
        Assert.Equal("PV-000001", sale.S("code"));
        Assert.Equal("completed", sale.S("status"));
        Assert.Equal("188.80", sale.S("subtotal"));
        Assert.Equal("7.45", sale.S("discountAmount"));
        Assert.Equal("181.35", sale.S("total"));
        Assert.Equal("18.65", sale.S("changeAmount"));
        Assert.Equal("12.00", sale.S("totalCost"));
        Assert.Equal(session, sale.S("cashSessionId"));
        Assert.Equal("4.0000", sale.S("items[0].unitCost"));
        Assert.Equal("8.0000", await Available(owner, a));
        // Each payment is a receivable already paid in its account
        Assert.Equal(["paid", "paid"], (await Api.Get("/v1/financial-installments?sourceType=sales_order", owner)).Expect(200).All("status"));
        var summary = (await Api.Get($"/v1/cash-sessions/{session}/summary", owner)).Expect(200);
        Assert.Equal("81.35", summary.S("cashSales"));
        Assert.Equal("131.35", summary.S("expected"));
        Assert.Equal(["cash", "pix"], summary["methods"].All("kind"));
    }

    [Fact]
    public async Task TheGeneralDiscountIsApportionedAndLimited()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var a = await StockedProduct(owner, "A", "10");
        var b = await StockedProduct(owner, "B", "30");
        var body = await Sale(owner, new { productId = a, quantity = "1" }, new { productId = b, quantity = "1" });
        body["generalDiscountAmount"] = "3.33";
        var calculated = (await Api.Post("/v1/sales-orders/calculate", body, owner)).Expect(200);
        Assert.Equal("36.67", calculated.S("total"));
        Assert.Equal(["0.83", "2.50"], calculated["items"].All("apportionedDiscount"));
        Assert.Equal(["UN", "UN"], calculated["items"].All("unitCode"));
        // Above 10% needs sales.discount_override
        body["generalDiscountAmount"] = "5";
        (await Api.Post("/v1/sales-orders", body, seller)).Problem(403, "discount_requires_approval");
        var id = await Create(owner, "/v1/sales-orders", body);
        Assert.NotNull((await Api.Get("/v1/sales-orders/" + id, owner)).Expect(200).S("approvedDiscountBy"));
    }

    [Fact]
    public async Task AConfirmedSaleReservesTheStock()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "10");
        var id = await Create(owner, "/v1/sales-orders", await Sale(owner, new { productId = a, quantity = "4" }));
        var quote = (await Api.Post($"/v1/sales-orders/{id}/quote", null, owner)).Expect(200);
        Assert.Equal("quote", quote.S("status"));
        Assert.NotNull(quote.S("validUntil"));
        Assert.Equal("confirmed", (await Api.Post($"/v1/sales-orders/{id}/confirm", null, owner)).Expect(200).S("status"));
        Assert.Equal("6.0000", await Available(owner, a));
        // Changing the items moves the reservation; more than available is refused
        (await Api.Put("/v1/sales-orders/" + id, await Sale(owner, new { productId = a, quantity = "11" }), owner)).Problem(409, "insufficient_stock");
        (await Api.Put("/v1/sales-orders/" + id, await Sale(owner, new { productId = a, quantity = "7" }), owner)).Expect(204);
        Assert.Equal("3.0000", await Available(owner, a));
        Assert.Equal("cancelled", (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Desistiu" }, owner)).Expect(200).S("status"));
        Assert.Equal("10.0000", await Available(owner, a));
        (await Api.Post($"/v1/sales-orders/{id}/confirm", null, owner)).Expect(409);
    }

    [Fact]
    public async Task StoreCreditMakesAnOpenReceivable()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "100");
        var body = await Sale(owner, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = new[] { new { paymentMethodId = await Method(owner, "store_credit"), amount = "100", installments = 3 } };
        Assert.NotNull((await Api.Post("/v1/sales-orders", body, owner)).Expect(422)["errors"]!["customerId"]);
        var customer = await Create(owner, "/v1/partners", new { personType = "individual", name = "Maria" });
        body["customerId"] = customer;
        var id = await Create(owner, "/v1/sales-orders", body);
        Assert.Equal("Maria", (await Api.Get("/v1/sales-orders/" + id, owner)).Expect(200).S("customerName"));
        var installments = (await Api.Get("/v1/financial-installments?partnerId=" + customer, owner)).Expect(200);
        Assert.Equal(["33.34", "33.33", "33.33"], installments.All("amount"));
        Assert.Equal(["open", "open", "open"], installments.All("status"));
        // Once a part is paid, the sale is only cancelled after reversing it
        (await Api.Post($"/v1/financial-installments/{installments.S("[0].id")}/settle", new { accountId = await CashAccount(owner) }, owner)).Expect(200);
        (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Devolução" }, owner)).Problem(409, "title_has_settlements");
    }

    [Fact]
    public async Task CancellingACompletedSaleUndoesIt()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "50");
        await OpenCash(owner, "0");
        var body = await Sale(owner, new { productId = a, quantity = "2" });
        body["complete"] = true;
        body["payments"] = new[] { new { paymentMethodId = await Method(owner, "cash"), amount = "100" } };
        var id = await Create(owner, "/v1/sales-orders", body);
        var account = await CashAccount(owner);
        Assert.Equal("100.00", (await Api.Get("/v1/financial-accounts/" + account, owner)).Expect(200).S("currentBalance"));
        var cancelled = (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Devolução" }, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("Devolução", cancelled.S("cancelReason"));
        Assert.Equal("10.0000", await Available(owner, a));
        Assert.Equal("0.00", (await Api.Get("/v1/financial-accounts/" + account, owner)).Expect(200).S("currentBalance"));
        Assert.Equal(["cancelled"], (await Api.Get("/v1/financial-titles?sourceType=sales_order", owner)).Expect(200).All("status"));
        Assert.Equal(["sale_return", "sale"], (await Api.Get("/v1/stock/movements?sourceId=" + id, owner)).Expect(200).All("reason"));
    }

    [Fact]
    public async Task TheCashIsClosedWithTheDifference()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var a = await StockedProduct(owner, "A", "30");
        var session = await OpenCash(seller, "100");
        var store = await Store(seller);
        (await Api.Post("/v1/cash-sessions/open", new { storeId = store, financialAccountId = await CashAccount(seller) }, seller))
            .Problem(409, "cash_session_open");
        Assert.Equal(session, (await Api.Get("/v1/cash-sessions/current?storeId=" + store, seller)).Expect(200).S("id"));
        var body = await Sale(seller, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = new[] { new { paymentMethodId = await Method(seller, "cash"), amount = "30", receivedAmount = "50" } };
        await Create(seller, "/v1/sales-orders", body);
        Assert.Equal("cash_supply", (await Api.Post($"/v1/cash-sessions/{session}/supply", new { amount = "20", description = "Troco" }, seller))
            .Expect(200).S("kind"));
        Assert.Equal("cash_withdrawal", (await Api.Post($"/v1/cash-sessions/{session}/withdrawal", new { amount = "40" }, seller)).Expect(200).S("kind"));
        // 100 + 30 + 20 − 40 = 110; counted 108
        var closed = (await Api.Post($"/v1/cash-sessions/{session}/close", new { closingAmountDeclared = "108" }, seller)).Expect(200);
        Assert.Equal("closed", closed.S("status"));
        Assert.Equal("110.00", closed.S("closingAmountExpected"));
        Assert.Equal("-2.00", closed.S("difference"));
        Assert.Equal("30.00", closed.S("closingSummary[0].amount"));
        var adjustments = (await Api.Get($"/v1/financial-transactions?cashSessionId={session}&kind=cash_closing_adjustment", owner)).Expect(200);
        Assert.Single(adjustments.AsArray());
        Assert.Equal("debit", adjustments.S("[0].direction"));
        (await Api.Get("/v1/cash-sessions/current?storeId=" + store, seller)).Expect(404);
    }

    [Fact]
    public async Task ASellerSeesOnlyTheirSales()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var a = await StockedProduct(owner, "A", "10");
        var mine = await Create(seller, "/v1/sales-orders", await Sale(seller, new { productId = a, quantity = "1" }));
        var others = await Create(owner, "/v1/sales-orders", await Sale(owner, new { productId = a, quantity = "1" }));
        Assert.Equal([mine], (await Api.Get("/v1/sales-orders", seller)).Expect(200).All("id"));
        (await Api.Get("/v1/sales-orders/" + others, seller)).Expect(404);
        Assert.Null((await Api.Get("/v1/sales-orders/" + mine, seller)).Expect(200).S("totalCost"));
        Assert.Equal(2, (await Api.Get("/v1/sales-orders", owner)).Expect(200).AsArray().Count);
    }

    [Fact]
    public async Task ASaleIsDuplicatedAndPrinted()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "90.25");
        var id = await Create(owner, "/v1/sales-orders", await Sale(owner, new { productId = a, quantity = "2", unitPrice = "90" }));
        var copy = (await Api.Post($"/v1/sales-orders/{id}/duplicate", null, owner)).Expect(201);
        Assert.Equal("draft", copy.S("status"));
        Assert.Equal("PV-000002", copy.S("code"));
        Assert.Equal("90.25", (await Api.Get("/v1/sales-orders/" + copy.S("id"), owner)).Expect(200).S("items[0].unitPrice"));
        var print = (await Api.Get($"/v1/sales-orders/{copy.S("id")}/print", owner)).Expect(200);
        Assert.Equal(owner.CompanyId, print.S("company.document"));
        Assert.Equal("Consumidor final", print.S("customer.name"));
        Assert.Equal("cento e oitenta reais e cinquenta centavos", print.S("totalInWords"));
    }

    [Fact]
    public async Task ACardFeeIsAnExpense()
    {
        var owner = await Api.Signup("Loja A");
        var a = await StockedProduct(owner, "A", "200");
        var card = await Method(owner, "credit_card");
        var method = (await Api.Get("/v1/payment-methods/" + card, owner)).Expect(200).AsObject();
        method["feePercent"] = "3.5";
        (await Api.Put("/v1/payment-methods/" + card, method.ToJsonString(), owner)).Expect(204);
        var body = await Sale(owner, new { productId = a, quantity = "1" });
        body["complete"] = true;
        body["payments"] = new[] { new { paymentMethodId = card, amount = "200", installments = 3 } };
        await Create(owner, "/v1/sales-orders", body);
        var account = method.S("financialAccountId");
        var transactions = (await Api.Get("/v1/financial-transactions?accountId=" + account, owner)).Expect(200);
        Assert.Equal(["fee", "settlement"], transactions.All("kind"));
        Assert.Equal("7.00", transactions.S("[0].amount"));
        Assert.Equal("193.00", (await Api.Get("/v1/financial-accounts/" + account, owner)).Expect(200).S("currentBalance"));
    }
}
