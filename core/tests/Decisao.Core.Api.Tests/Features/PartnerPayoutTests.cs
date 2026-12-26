using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class PlatformPartnersTests
{
    [Fact]
    public async Task ConcurrentPayoutsSettleTheBalanceOnceAndLateRefundsUseTheOriginalRate()
    {
        var (op, _, _, _) = await Api.Operator();
        var partner = (await Api.Post("/v1/platform/partners",
            new { name = "Parceiro", kind = "accountant", commissionPercent = "20" }, op)).Expect(201);
        var id = partner.S("id");
        var path = $"/v1/platform/partners/{id}";
        var owner = await SignUp("Loja indicada", partner.S("referralCode"));
        var invoice = await OpenInvoice(owner);
        var invoicePath = $"/v1/platform/invoices/{invoice}";
        (await Api.Post(invoicePath + "/mark-paid", new { note = "Pix" }, op)).Expect(200);

        var payout = new { method = "pix" };
        var requests = await Task.WhenAll(
            Api.Post(path + "/payouts", payout, op),
            Api.Post(path + "/payouts", payout, op));
        var created = Assert.Single(requests, reply => reply.Status == 201).Expect(201);
        Assert.Single(requests, reply => reply.Status == 409).Problem(409, "nothing_to_pay");
        Assert.Equal("15.98", created.S("amount"));
        Assert.Equal(1L, await Api.Scalar<long>(
            "select count(*) from platform_audit where action = 'partner.payout' and target_id = $1", id));

        partner["commissionPercent"] = "5.00";
        (await Api.Put(path, partner, op)).Expect(200);
        (await Api.Post(invoicePath + "/refund", new { amount = "39.95", reason = "Devolução parcial" }, op)).Expect(200);
        var unpaid = (await Api.Get(path + "/commissions?unpaid=true", op)).Expect(200);
        Assert.Single(unpaid.AsArray());
        Assert.Equal("-7.99", unpaid.S("0.amount"));
        Assert.Equal("20.00", unpaid.S("0.percent"));
        Assert.Equal("-7.99", (await Api.Get(path, op)).Expect(200).S("balance"));
        (await Api.Post(path + "/payouts", payout, op)).Problem(409, "nothing_to_pay");
        var history = (await Api.Get(path + "/payouts", op)).Expect(200);
        Assert.Single(history.AsArray());
        Assert.Equal(created.S("id"), history.S("0.id"));
        Assert.Equal("15.98", history.S("0.amount"));
    }

    [Fact]
    public async Task PartnerPortalIgnoresSuppliedPartnerIdAndCannotSettleAnotherBalance()
    {
        var (op, _, _, _) = await Api.Operator();
        var partner = (await Api.Post("/v1/platform/partners", new { name = "Portal" }, op)).Expect(201);
        var other = (await Api.Post("/v1/platform/partners",
            new { name = "Outro", commissionPercent = "20" }, op)).Expect(201);
        var portal = await PartnerSession(op, partner.S("id"), Values.Email("portal"));
        var owner = await SignUp("Loja de outro parceiro", other.S("referralCode"));
        var invoice = await OpenInvoice(owner);
        (await Api.Post($"/v1/platform/invoices/{invoice}/mark-paid", new { note = "Pix" }, op)).Expect(200);
        var otherId = other.S("id");
        var path = $"/v1/platform/partners/{otherId}";
        var payout = new { method = "pix" };
        (await Api.Post(path + "/payouts", payout, portal)).Problem(403, "forbidden");
        (await Api.Post(path + "/payouts", payout, op)).Expect(201);
        foreach (var resource in new[] { "companies", "commissions", "payouts" })
        {
            Assert.Single((await Api.Get($"{path}/{resource}", op)).Expect(200).AsArray());
            (await Api.Get($"{path}/{resource}", portal)).Problem(403, "forbidden");
            var own = await Api.Get($"/v1/platform/partner/{resource}?partnerId={otherId}", portal);
            Assert.Empty(own.Expect(200).AsArray());
        }
    }
}
