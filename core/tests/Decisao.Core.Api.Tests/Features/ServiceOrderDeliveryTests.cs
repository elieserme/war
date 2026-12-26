using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class ServiceOrderTests
{
    private async Task<string> CompleteLaborAsync(Session owner)
    {
        var body = await Order(owner, await Customer(owner), new { productId = await Labor(owner), quantity = "1" });
        var id = await Api.Create(owner, "/v1/service-orders", body);
        await MoveTo(owner, id, "in_progress", 200);
        (await Act(owner, id, "complete", new { solution = "Serviço realizado" })).Expect(200);
        return id;
    }

    [Fact]
    public async Task SplitDeliveryKeepsEachCardFeeAndDoesNotSettleAgainOnRetry()
    {
        var owner = await Api.SignUp("Loja A");
        var id = await CompleteLaborAsync(owner);
        var card = (await Api.Get("/v1/payment-methods?kind=credit_card", owner)).Expect(200)[0].S("id");
        var pix = (await Api.Get("/v1/payment-methods?kind=pix", owner)).Expect(200)[0].S("id");
        var method = (await Api.Get("/v1/payment-methods/" + card, owner)).Expect(200);
        method["feePercent"] = "3.5";
        (await Api.Put("/v1/payment-methods/" + card, method, owner)).Expect(204);
        var body = new
        {
            payments = new[]
            {
                new { paymentMethodId = card, amount = "10.10" },
                new { paymentMethodId = pix, amount = "59.80" },
                new { paymentMethodId = card, amount = "10.10" }
            }
        };

        var replies = await Task.WhenAll(Act(owner, id, "deliver", body), Act(owner, id, "deliver", body));
        var delivered = Assert.Single(replies, r => r.Status == 200).Expect(200);
        Assert.Single(replies, r => r.Status == 409);
        Assert.Equal("80.00", delivered.S("paidAmount"));
        Assert.Equal(3, delivered["payments"]!.AsArray().Count);
        Assert.Equal(2, delivered["payments"].All("paymentMethodId").Count(x => x == card));
        Assert.Single(delivered["history"].All("toStatus"), status => status == "delivered");
        var titles = (await Api.Get($"/v1/financial-titles?sourceType=service_order&sourceId={id}", owner)).Expect(200);
        Assert.Equal(3, titles.AsArray().Count);
        Assert.All(titles.AsArray(), title => Assert.Equal("paid", title.S("status")));
        Assert.Equal(["0.00", "0.35", "0.35"], titles.AsArray().Select(t => t.S("installments.0.feeAmount")).Order());
    }

    [Fact]
    public async Task InvalidSecondMethodRollsBackTheFirstPaymentAndPreservesCompletion()
    {
        var owner = await Api.SignUp("Loja A");
        var id = await CompleteLaborAsync(owner);
        var pix = (await Api.Get("/v1/payment-methods?kind=pix", owner)).Expect(200)[0].S("id");
        var body = new
        {
            payments = new[]
            {
                new { paymentMethodId = pix, amount = "30.00" },
                new { paymentMethodId = Guid.CreateVersion7().ToString(), amount = "50.00" }
            }
        };
        (await Act(owner, id, "deliver", body)).Invalid("payments[1].paymentMethodId");
        var order = (await Api.Get("/v1/service-orders/" + id, owner)).Expect(200);
        Assert.Equal("completed", order.S("status"));
        Assert.Empty(order["payments"]!.AsArray());
        Assert.DoesNotContain("delivered", order["history"].All("toStatus"));
        Assert.Empty((await Api.Get($"/v1/financial-titles?sourceType=service_order&sourceId={id}", owner)).Expect(200).AsArray());
    }
}
