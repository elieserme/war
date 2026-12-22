using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Decisao.Api.Billing;
using Decisao.Api.Common.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Supplies controlled payment provider responses to the notification and reconciliation tests.</summary>
    private sealed class SimulatedPayments(int paymentId = 31415926) : HttpMessageHandler
    {
        internal int Requests;
        internal object? Result;

        /// <summary>Simulates provider lookups without making external requests.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"https://api.mercadopago.com/v1/payments/{paymentId}", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Interlocked.Increment(ref Requests);
            return Task.FromResult(Result == null ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(Result) });
        }
    }

    /// <summary>Prepares a controlled payment provider environment.</summary>
    private WebApplicationFactory<Program> PaymentSandbox(CompanyScope payer, SimulatedPayments provider, string secret) =>
        app.WithWebHostBuilder(builder => builder
            .UseEnvironment("Development")
            .UseSetting("Billing:MercadoPago:SandboxEnabled", "true")
            .UseSetting("Billing:MercadoPago:Reconciliation:Enabled", "true")
            .UseSetting("Billing:MercadoPago:Reconciliation:TenantId", payer.TenantId.ToString())
            .UseSetting("Billing:MercadoPago:Reconciliation:CompanyId", payer.CompanyId.ToString())
            .UseSetting("Billing:MercadoPago:WebhookSecret", secret)
            .UseSetting("Billing:MercadoPago:AccessToken", Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
            .UseSetting("Billing:MercadoPago:CollectorId", "987654")
            .UseSetting("Billing:MercadoPago:ActorId", payer.ActorId.ToString())
            .ConfigureServices(s => s.AddHttpClient("mercado-pago-sandbox")
                .ConfigurePrimaryHttpMessageHandler(() => provider)));

    /// <summary>Checks that reconciliation restores access only for the configured payer.</summary>
    [Fact]
    public async Task PaymentNotificationRecheckReleasesMonthlyHoldOnlyForConfiguredPayer()
    {
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits("861042370093")), 201);
        Use(owner, signup);
        var tenant = await VerticalTenant(Id(signup.GetProperty("user")));
        const string plan = "../billing/plan";
        var companyId = (await Call(owner, plan)).GetProperty("payerId").GetGuid();
        await Call(owner, plan + "/monthly", new { operationId = Ids.New(), companyId, expectedPrice = 499m });
        await db.AgeMonthly(tenant);
        var payer = new CompanyScope(tenant, companyId, Ids.New(), Ids.New());
        var invoice = (await Call(owner, plan)).GetProperty("outstandingInvoice").GetProperty("invoiceId").GetGuid();
        var billing = new TenantBilling(db.Session, TimeProvider.System);
        Assert.Null(await billing.ApplyRefundAsync(payer, invoice, "monthly-notice", "31415927", 499m, 19m));
        var provider = new SimulatedPayments(31415927);
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var sandbox = PaymentSandbox(payer, provider, secret);
        await using var scope = sandbox.Services.CreateAsyncScope();
        using var unrelated = PaymentSandbox(payer with { CompanyId = Ids.New() }, new SimulatedPayments(), secret);
        await using var isolated = unrelated.Services.CreateAsyncScope();
        Assert.Equal(0, (await PaymentNotification.Reconcile(isolated.ServiceProvider, 0, default)).Checked);
        Assert.Equal("read_only", Value(await Call(owner, "../billing/access"), "status"));
        provider.Result = new { id = 31415927, collector_id = 987654, currency_id = "BRL", live_mode = false,
            status = "approved", transaction_amount = 499m, transaction_amount_refunded = 0m,
            external_reference = $"dn1:{tenant:N}:{companyId:N}:{invoice:N}" };
        Assert.Equal(1, (await PaymentNotification.Reconcile(scope.ServiceProvider, 0, default)).Confirmed);
        Assert.Equal("current", Value(await Call(owner, "../billing/access"), "status"));
        Assert.Equal("19.00", Value((await Call(owner, plan)).GetProperty("latestInvoice"), "refunded"));
        Assert.Equal(0, (await PaymentNotification.Reconcile(scope.ServiceProvider, 0, default)).Checked);
        Assert.Equal(1, provider.Requests);
    }

    /// <summary>Requires provider confirmation and applies repeated notifications once.</summary>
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
        using var sandbox = PaymentSandbox(payer, provider, secret);
        using var client = sandbox.CreateClient();
        // Sends a controlled notification with optional delay or invalid input.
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
        // Counts stored provider approvals in the payer scope.
        Task<int> Count() => db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<ApprovedPayment>().CountAsync(ct));
        Assert.Equal(0, await Count());
        // Executes a reconciliation pass against the test provider.
        async Task<PaymentNotification.ReconciliationResult> Check()
        {
            await using var scope = sandbox.Services.CreateAsyncScope();
            return await PaymentNotification.Reconcile(scope.ServiceProvider, 0, default);
        }
        var refund = approved with { status = "refunded", transaction_amount_refunded = approved.transaction_amount };
        provider.Result = approved with { transaction_amount_refunded = 2.25m };
        Assert.All(await Task.WhenAll(Notify("early"), Notify("early"), Notify("early-retry")),
            code => Assert.Equal(HttpStatusCode.Accepted, code));
        Assert.Equal(2, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundNotice>().CountAsync(ct)));
        Assert.Equal(0, await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundCredit>().CountAsync(ct)));
        provider.Result = null;
        Assert.Equal(new PaymentNotification.ReconciliationResult(1, 0, 1), await Check());
        foreach (var invalid in new[] {
            refund,
            approved with { transaction_amount_refunded = 2.25m },
            approved with { status = "pending" },
            approved with { live_mode = true },
            approved with { transaction_amount = 51m },
            approved with { external_reference = $"dn1:{payer.TenantId:N}:{payer.CompanyId:N}:{Ids.New():N}" },
            approved with { external_reference = $"dn1:{payer.TenantId:N}:{Ids.New():N}:{invoice:N}" },
            approved with { external_reference = $"dn1:{db.SecondTenantId:N}:{payer.CompanyId:N}:{invoice:N}" }
        })
        {
            provider.Result = invalid;
            Assert.Equal(new PaymentNotification.ReconciliationResult(1, 0, 0), await Check());
        }
        Assert.Equal(0, await Count());
        provider.Result = approved;
        await Task.WhenAll(Check(), Check());
        Assert.Equal(1, await Count());
        Assert.Equal(2.25m, await db.Session.RunAsync(payer, (ctx, ct) =>
            ctx.Set<RefundCredit>().Select(x => x.Amount).SingleAsync(ct)));
        var attempts = provider.Requests;
        Assert.Equal(0, (await Check()).Checked);
        Assert.Equal(attempts, provider.Requests);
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
        // Reads recorded refund credits for duplicate detection.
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
        Assert.Equal(0, (await Check()).Checked);
        Assert.False(await db.Session.RunAsync(payer, (ctx, ct) => ctx.Set<RefundCredit>()
            .AnyAsync(x => x.ApprovedPaymentId == different, ct)));
    }
}
