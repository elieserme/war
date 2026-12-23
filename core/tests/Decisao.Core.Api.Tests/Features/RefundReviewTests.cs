using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class RefundReviewTests(ApiFixture fixture)
{
    [Fact]
    public async Task OnlyTheLatestDivergentNoticeCanBeDismissedWithoutMovingMoney()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var (op, id, _, _) = await api.Operator();
        var owner = await api.SignUp("Loja");
        var other = await api.SignUp("Outra");
        var seller = await api.Member(owner, "seller");
        await api.Exec("update subscription set trial_ends_at = now() - interval '8 days' where company_id = $1", owner.CompanyId);
        await api.Cycle(owner.CompanyId, DateTime.UtcNow);
        var inv = (await api.Get("/v1/billing/subscription", owner)).Expect(200).S("openInvoice.id");
        const string list = "/v1/billing/refund-reviews";
        const string paymentId = "88001";
        mp.Pay(paymentId, inv, "refunded", "79.90", "pix", "bank_transfer");
        mp.Payments[paymentId]["transaction_amount_refunded"] = 10m;
        async Task Notify(string eventId, string payment) =>
            (await FakeMercadoPago.Notify(api, eventId, payment, FakeMercadoPago.Secret)).Expect(200);
        await Notify("8801", paymentId);
        await Notify("8802", paymentId);
        (await api.Get(list, seller)).Problem(403, "forbidden");
        Assert.Empty((await api.Get(list, other)).Expect(200).AsArray());
        var rows = (await api.Get(list, owner)).Expect(200);
        Assert.Single(rows.AsArray());
        Assert.Equal("10.00", rows.S("0.pendingRefundAmount"));
        var parts = rows.S("0.reviewReference").Split('/');
        Assert.Equal(inv, parts[2]);
        var path = $"/v1/platform/tenants/{parts[0]}/companies/{parts[1]}/invoices/{inv}/refund-reviews";
        (await api.Get(path.Replace(parts[0], Guid.NewGuid().ToString(), StringComparison.Ordinal), op)).Expect(404);
        var dismiss = path + "/dismiss";
        var input = new { paymentId, cumulativeAmount = "10.00", reason = "Pagamento divergente" };
        (await api.Post(dismiss, input, op)).Problem(409, "payment_not_mismatched");
        mp.Pay("88002", inv, "approved", "79.90", "pix", "bank_transfer");
        await Notify("8803", "88002");
        mp.Payments[paymentId]["transaction_amount_refunded"] = 20m;
        await Notify("8804", paymentId);
        (await api.Post(dismiss, input, op)).Problem(409, "notice_changed");
        var current = input with { cumulativeAmount = "20.00" };
        (await api.Post(dismiss, current with { reason = "" }, op)).Invalid("reason");
        (await api.Post(dismiss, current, op)).Expect(204);
        (await api.Post(dismiss, current, op)).Expect(204);
        (await api.Post(dismiss, current with { reason = "Outra" }, op)).Problem(409, "already_dismissed");
        var review = (await api.Get(path, op)).Expect(200);
        Assert.Equal("88002", review.S("approvedPaymentId"));
        Assert.Empty(review["pending"]!.AsArray());
        Assert.Single(review["dismissed"]!.AsArray());
        Assert.Equal(id, review.S("dismissed.0.administratorId"));
        Assert.Empty((await api.Get(list, owner)).Expect(200).AsArray());
        Assert.Empty(mp.Refunds);
    }
}
