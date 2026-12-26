using System.Text.Json;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class PaymentWebhookTests(ApiFixture fixture)
{
    private static async Task<string> OpenInvoice(TestApi api, Session owner)
    {
        await api.Exec("update subscription set trial_ends_at = now() - interval '8 days' where company_id = $1", owner.CompanyId);
        await api.Cycle(owner.CompanyId, DateTime.UtcNow);
        return (await api.Get("/v1/billing/subscription", owner)).Expect(200).S("openInvoice.id");
    }

    [Fact]
    public async Task ADelayedLookupFailureCannotReopenACompletedNotification()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var owner = await api.SignUp("Loja");
        var invoice = await OpenInvoice(api, owner);
        mp.Pay("91001", invoice, "approved", "79.90", "pix", "bank_transfer");
        Task<Reply> Notify() => FakeMercadoPago.Notify(api, "9101", "91001", FakeMercadoPago.Secret);

        // Hold the first lookup until the second delivery has committed the settlement.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = 0;
        mp.FailLookupAsync = async () =>
        {
            if (Interlocked.Increment(ref lookups) != 1) return false;
            started.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(15));
            return true;
        };
        var delayed = Notify();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            (await Notify()).Expect(200);
        }
        finally
        {
            release.TrySetResult();
        }
        (await delayed).Problem(502, "payment_provider_error");
        Assert.True(await api.Scalar<bool>(
            "select processed_at is not null and error is null from payment_event where external_id = '9101'"));
        (await Notify()).Expect(200);
        Assert.Equal(2, lookups);
        Assert.Equal(1, await api.Mails(owner.Email, "invoice_paid"));
    }

    [Fact]
    public async Task FailedLookupCanRetryAndASecondPaymentIsRefundedWithAStableKey()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var owner = await api.SignUp("Loja");
        var invoice = await OpenInvoice(api, owner);
        Task<Reply> Notify(string id, string payment) => FakeMercadoPago.Notify(api, id, payment, FakeMercadoPago.Secret);
        (await Notify("9201", "92001")).Problem(502, "payment_provider_error");
        Assert.True(await api.Scalar<bool>(
            "select processed_at is null and error is not null from payment_event where external_id = '9201'"));
        mp.Pay("92001", invoice, "approved", "79.90", "pix", "bank_transfer");
        (await Notify("9201", "92001")).Expect(200);
        Assert.True(await api.Scalar<bool>(
            "select processed_at is not null and error is null from payment_event where external_id = '9201'"));

        mp.Pay("92002", invoice, "approved", "79.90", "visa", "credit_card");
        (await Notify("9202", "92002")).Expect(200);
        (await Notify("9202", "92002")).Expect(200);
        var refund = Assert.Single(mp.Refunds);
        Assert.Equal("92002", refund.S("payment"));
        Assert.Equal("duplicate-92002", refund.S("key"));
        var detail = (await api.Get("/v1/billing/invoices/" + invoice, owner)).Expect(200);
        Assert.Equal("92001", detail.S("paymentId"));
        Assert.Equal("paid", detail.S("status"));
        Assert.Empty(detail["refunds"]!.AsArray());
    }

    [Fact]
    public async Task ConcurrentApprovalsAndChargebacksPostOneCommissionAndOneReversal()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var (op, _, _, _) = await api.Operator();
        var partner = (await api.Post("/v1/platform/partners",
            new { name = "Parceiro", kind = "accountant", commissionPercent = "20" }, op)).Expect(201);
        var email = Values.Email("loja");
        var signup = JsonSerializer.SerializeToNode(Values.SignUpBody(email, Values.Cnpj(), "Loja"))!;
        signup["referralCode"] = partner.S("referralCode");
        var owner = TestApi.SessionOf((await api.Post("/v1/auth/signup", signup)).Expect(201), email);
        var invoice = await OpenInvoice(api, owner);
        Task<Reply> Notify(string id) => FakeMercadoPago.Notify(api, id, "93001", FakeMercadoPago.Secret);
        mp.Pay("93001", invoice, "approved", "79.90", "visa", "credit_card");
        foreach (var reply in await Task.WhenAll(Notify("9301"), Notify("9302"))) reply.Expect(200);
        Assert.Equal(1, await api.Mails(email, "invoice_paid"));
        partner["commissionPercent"] = "5.00";
        (await api.Put("/v1/platform/partners/" + partner.S("id"), partner, op)).Expect(200);
        mp.Pay("93001", invoice, "charged_back", "79.90", "visa", "credit_card");
        foreach (var reply in await Task.WhenAll(Notify("9303"), Notify("9304"))) reply.Expect(200);
        var detail = (await api.Get("/v1/billing/invoices/" + invoice, owner)).Expect(200);
        Assert.Equal("refunded", detail.S("status"));
        Assert.Single(detail["refunds"]!.AsArray());
        var commissions = (await api.Get($"/v1/platform/partners/{partner.S("id")}/commissions", op)).Expect(200);
        Assert.Equal(2, commissions.AsArray().Count);
        Assert.Equal("-15.98", commissions.S("0.amount"));
        Assert.Equal("15.98", commissions.S("1.amount"));
        Assert.Empty(mp.Refunds);
    }
}
