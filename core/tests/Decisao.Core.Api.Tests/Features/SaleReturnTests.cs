using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class SalesTests
{
    [Fact]
    public async Task ReturnsRoundCumulativeDiscountsAndPreserveBothLedgersOnRetry()
    {
        var owner = await Api.SignUp("Devolução");
        var other = await Api.SignUp("Outra");
        var product = await Stocked(owner, "DEV", "10");
        var session = await OpenCash(owner, "0");
        var body = await Sale(owner, new { productId = product, quantity = "3" });
        body["complete"] = true;
        body["generalDiscountAmount"] = "0.01";
        body["payments"] = Payments(new { paymentMethodId = await Method(owner, "cash"), amount = "29.99" });
        var id = await Api.Create(owner, "/v1/sales-orders", body);
        var sale = "/v1/sales-orders/" + id;
        var path = sale + "/returns";
        var line = (await Api.Get(sale, owner)).Expect(200).S("items.0.id");
        var request = new { id = Guid.CreateVersion7(), reason = "Troca", expectedReturnedAmount = "0.00", expectedAmount = "10.00",
            items = new[] { new { saleItemId = line, quantity = "1.0000" } } };
        (await Api.Get(path, other)).Expect(404);
        (await Api.Post(path, request, other)).Expect(404);
        var first = await Api.Post(path, request, owner);
        first.Expect(201);
        Assert.Equal(first.Text, (await Api.Post(path, request, owner)).Text);
        (await Api.Post(path, request with { reason = "Alterado" }, owner)).Problem(409, "operation_conflict");
        (await Api.Post(path, request with { id = Guid.CreateVersion7() }, owner)).Problem(409, "return_changed");
        Assert.Equal("8.0000", await Available(owner, product));
        (await Api.Post(sale + "/cancel", new { reason = "Devolução" }, owner)).Problem(409, "sale_returned");
        var next = request with { id = Guid.CreateVersion7(), expectedReturnedAmount = "10.00", expectedAmount = "9.99" };
        (await Api.Post(path, next, owner)).Expect(201);
        (await Api.Post(path, request with { id = Guid.CreateVersion7(), expectedReturnedAmount = "19.99" }, owner)).Expect(201);
        Assert.Equal(3, (await Api.Get(path, owner)).Expect(200).AsArray().Count);
        Assert.Equal("29.99", (await Api.Get(sale, owner)).Expect(200).S("returnedAmount"));
        Assert.Equal("10.0000", await Available(owner, product));
        Assert.Equal("0.00", await Balance(owner, await CashAccount(owner)));
        Assert.Equal("0.00", (await Api.Get($"/v1/cash-sessions/{session}/summary", owner)).Expect(200).S("expected"));
    }
}
