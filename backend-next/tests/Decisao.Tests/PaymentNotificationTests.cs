using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private sealed class SimulatedPayments : HttpMessageHandler
    {
        internal int Requests;
        internal object? Result;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://api.mercadopago.com/v1/payments/31415926", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Interlocked.Increment(ref Requests);
            return Task.FromResult(Result == null ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result) });
        }
    }

    [Fact]
    public async Task PaymentNotificationVerifiesProviderBeforeApplyingOnce()
    {
        const string path = "/v1/billing/mercado-pago/notifications?type=payment&data.id=31415926";
        using var disabled = Client();
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.PostAsync(path, null)).StatusCode);
        var payer = db.Scope(db.TenantId);
        var invoice = Ids.New();
        await db.Session.RunAsync(payer, (ctx, _) => {
            ctx.Add(new Company(payer.TenantId, payer.CompanyId, "00000000059", "Sandbox"));
            ctx.Add(new Subscription(payer.TenantId, Ids.New(), 2));
            ctx.Add(new BillingInvoice(payer.TenantId, payer.CompanyId, invoice, 49.90m));
            return Task.FromResult(true);
        });
        var provider = new SimulatedPayments();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var sandbox = app.WithWebHostBuilder(builder => builder
            .UseEnvironment("Development")
            .UseSetting("Billing:MercadoPago:SandboxEnabled", "true")
            .UseSetting("Billing:MercadoPago:WebhookSecret", secret)
            .UseSetting("Billing:MercadoPago:AccessToken", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
            .UseSetting("Billing:MercadoPago:CollectorId", "987654")
            .UseSetting("Billing:MercadoPago:ActorId", payer.ActorId.ToString())
            .ConfigureServices(s => s.AddHttpClient("mercado-pago-sandbox")
                .ConfigurePrimaryHttpMessageHandler(() => provider)));
        using var client = sandbox.CreateClient();
        async Task<HttpStatusCode> Notify(string requestId, int delay = 0, bool bad = false, bool duplicate = false)
        {
            var ts = DateTimeOffset.UtcNow.AddMinutes(delay).ToUnixTimeSeconds();
            var signed = $"id:31415926;request-id:{requestId};ts:{ts};";
            var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signed));
            using var request = new HttpRequestMessage(HttpMethod.Post, path + (duplicate ? "&data.id=77" : ""));
            request.Headers.Add("x-request-id", bad ? "changed" : requestId);
            request.Headers.Add("x-signature", $"ts={ts},v1={Convert.ToHexString(mac)}");
            request.Content = JsonContent.Create(new { status = "approved", transaction_amount = 999, tenantId = db.SecondTenantId });
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Notify("one", bad:true));
        Assert.Equal(HttpStatusCode.Unauthorized, await Notify("one", delay:-10));
        Assert.Equal(HttpStatusCode.Unauthorized, await Notify("one", duplicate:true));
        Assert.Equal(0, provider.Requests);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Notify("one"));
        var approved = new { id = 31415926, collector_id = 987654, currency_id = "BRL", live_mode = false,
            status = "approved", transaction_amount = 49.90m, transaction_amount_refunded = 0m,
            external_reference = $"dn1:{payer.TenantId:N}:{payer.CompanyId:N}:{invoice:N}" };
        provider.Result = approved with { status = "pending" };
        Assert.Equal(HttpStatusCode.OK, await Notify("one"));
        provider.Result = approved with { live_mode = true };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("one"));
        provider.Result = approved with { collector_id = 123 };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("one"));
        provider.Result = approved with { currency_id = "USD" };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("one"));
        provider.Result = approved with { transaction_amount_refunded = 1 };
        Assert.Equal(HttpStatusCode.Accepted, await Notify("early-one"));
        foreach (var invalid in new[] { -1m, 0.001m, 49.90m, 50m })
        {
            provider.Result = approved with { transaction_amount_refunded = invalid };
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("invalid"));
        }
        provider.Result = approved with { id = 444 };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("one"));
        provider.Result = approved with { transaction_amount = 50m };
        Assert.Equal(HttpStatusCode.Conflict, await Notify("one"));
        provider.Result = approved with { external_reference = $"dn1:{db.SecondTenantId:N}:{payer.CompanyId:N}:{invoice:N}" };
        Assert.Equal(HttpStatusCode.Conflict, await Notify("one"));
        Task<int> Count() => db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<ApprovedPayment>().CountAsync(ct));
        Assert.Equal(0, await Count());
        var refund = approved with { status = "refunded", transaction_amount_refunded = approved.transaction_amount };
        provider.Result = approved with { transaction_amount_refunded = 2.25m };
        Assert.All(await Task.WhenAll(Notify("early"), Notify("early"), Notify("early-retry")),
            code => Assert.Equal(HttpStatusCode.Accepted, code));
        Assert.Equal(2, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundNotice>().CountAsync(ct)));
        Assert.Equal(0, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundCredit>().CountAsync(ct)));
        provider.Result = approved;
        Assert.All(await Task.WhenAll(Notify("one"), Notify("one"), Notify("two")), code => Assert.Equal(HttpStatusCode.OK, code));
        Assert.Equal(1, await Count());
        provider.Result = refund with { transaction_amount_refunded = 1m };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Notify("partial"));
        provider.Result = approved with { transaction_amount_refunded = 10.25m };
        Assert.All(await Task.WhenAll(Notify("p1"), Notify("p1"), Notify("p2")), code => Assert.Equal(HttpStatusCode.OK, code));
        provider.Result = approved with { transaction_amount_refunded = 20m };
        Assert.Equal(HttpStatusCode.OK, await Notify("p3"));
        provider.Result = approved with { transaction_amount_refunded = 5m };
        Assert.Equal(HttpStatusCode.OK, await Notify("stale"));
        Task<decimal[]> Credits() => db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundCredit>()
            .OrderBy(x => x.CumulativeAmount).Select(x => x.Amount).ToArrayAsync(ct));
        Assert.Equal(new[] { 2.25m, 8m, 9.75m }, await Credits());
        var sibling = db.Scope(payer.TenantId);
        var otherInvoice = Ids.New();
        await db.Session.RunAsync(sibling, (ctx, _) => {
            ctx.Add(new Company(sibling.TenantId, sibling.CompanyId, "00000000060", "Sibling"));
            ctx.Add(new BillingInvoice(sibling.TenantId, sibling.CompanyId, otherInvoice, 49.90m));
            return Task.FromResult(true);
        });
        var billing = new TenantBilling(db.Session, TimeProvider.System);
        await billing.ApplyApprovedAsync(sibling, otherInvoice, "other-approval", "other-payment", 49.90m);
        await billing.ApplyFullRefundAsync(sibling, otherInvoice, "collision", "other-payment", 49.90m);
        provider.Result = refund;
        Assert.Equal(HttpStatusCode.Conflict, await Notify("collision"));
        Assert.Equal(0, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<PaymentRefund>().CountAsync(ct)));
        Assert.All(await Task.WhenAll(Notify("refund"), Notify("refund"), Notify("retry")), code => Assert.Equal(HttpStatusCode.OK, code));
        provider.Result = approved;
        Assert.Equal(HttpStatusCode.OK, await Notify("late"));
        provider.Result = approved with { transaction_amount_refunded = 35m };
        Assert.Equal(HttpStatusCode.OK, await Notify("late-partial"));
        Assert.Equal(new[] { 2.25m, 8m, 9.75m, 29.90m }, await Credits());
        Assert.Equal(1, await Count());
        Assert.Equal(1, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<PaymentRefund>().CountAsync(ct)));
        var unmatched = Ids.New();
        await db.Session.RunAsync(payer, (ctx, _) => {
            ctx.Add(new BillingInvoice(payer.TenantId, payer.CompanyId, unmatched, 49.90m));
            return Task.FromResult(true);
        });
        Assert.Null(await billing.ApplyFullRefundAsync(payer, unmatched, "notice-a", "payment-a", 49.90m));
        var different = await billing.ApplyApprovedAsync(payer, unmatched, "approval-b", "payment-b", 49.90m);
        Assert.False(await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundCredit>()
            .AnyAsync(x => x.ApprovedPaymentId == different, ct)));
    }
}
