using Decisao.Api.Billing;
using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks the first paid cycle starts once at the confirmed boundary.</summary>
    [Theory]
    [InlineData(false, "861042370083", false)]
    [InlineData(true, "861042370084", false)]
    [InlineData(false, "861042370085", true)]
    public async Task MonthlyStartsOnceAtConfirmedBoundary(bool trial, string document, bool expired)
    {
        const string plan = "../billing/plan";
        const string monthly = plan + "/monthly";
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits(document)), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        if (expired)
        {
            var preview = await Call(owner, plan + "/trial", new {});
            await db.ExpireTrial(tenant);
            await Call(owner, monthly, new {
                operationId = Guid.NewGuid(), companyId = preview.GetProperty("payerId").GetGuid(),
                expectedPrice = 499m, trialEndsAt = preview.GetProperty("trialEndsAt").GetDateTime()
            }, 409);
        }
        var offer = trial ? await Call(owner, plan + "/trial", new {}) : await Call(owner, plan);
        Assert.True(offer.GetProperty("canSubscribe").GetBoolean());
        var companyId = offer.GetProperty("payerId").GetGuid();
        var scope = new CompanyScope(tenant, companyId, actor, Guid.NewGuid());
        DateTime? trialEndsAt = trial ? offer.GetProperty("trialEndsAt").GetDateTime() : null;
        var order = new { operationId = Guid.NewGuid(), companyId, expectedPrice = 499m, trialEndsAt };
        await Call(owner, monthly, order with { companyId = Guid.NewGuid() }, 403);
        await Call(owner, monthly, order with { expectedPrice = 1m }, 409);
        if (trial) await Call(owner, monthly, order with { trialEndsAt = null }, 409);
        var replies = await Task.WhenAll(Call(owner, monthly, order), Call(owner, monthly, order));
        Assert.Equal(replies[0].GetRawText(), replies[1].GetRawText());
        Assert.Equal(trialEndsAt ?? replies[0].GetProperty("confirmedAt").GetDateTime(),
            replies[0].GetProperty("startsAt").GetDateTime());
        await Call(owner, monthly, order with { operationId = Guid.NewGuid() }, 409);
        await Call(owner, plan + "/trial", new {}, 409);
        if (trial)
        {
            await MonthlyBilling.Run(db.Source, actor);
            Assert.Equal(0, await db.Session.RunAsync(scope, (ctx, ct) => ctx.Set<BillingInvoice>().CountAsync(ct)));
            await db.ExpireTrial(tenant, true);
        }
        await Task.WhenAll(MonthlyBilling.Run(db.Source, actor), MonthlyBilling.Run(db.Source, actor));
        await db.Session.RunAsync(scope, async (ctx, ct) => {
            var period = await ctx.Set<MonthlyPeriod>().SingleAsync(ct);
            var invoice = await ctx.Set<BillingInvoice>().SingleAsync(ct);
            Assert.Equal(invoice.Id, period.InvoiceId);
            Assert.Equal(499m, invoice.Total);
            Assert.Equal((await ctx.Set<MonthlyContract>().SingleAsync(ct)).StartsAt, period.StartsAt);
            return true;
        });
        var current = await Call(owner, plan);
        Assert.Equal("empresarial", Value(current, "plan"));
        var latest = current.GetProperty("latestInvoice");
        Assert.Equal("499.00", Value(latest, "total"));
        Assert.Equal("0.00", Value(latest, "refunded"));
        Assert.Equal(current.GetProperty("monthlyStartsAt").GetDateTime(), latest.GetProperty("startsAt").GetDateTime());
        await Call(owner, "../stores", new { name = "Second" }, 201);
        var roleIds = new[] { Id((await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller")) };
        for (var i = 0; i < 2; i++)
            await Call(owner, "../users/invitations", new { email = Email($"monthly-{document}-{i}"), roleIds }, 201);
        Assert.Equal(2, (await Call(owner, plan)).GetProperty("usage").GetProperty("reservedSeats").GetInt32());
    }

    /// <summary>Checks the exclusive access cutoff after cancellation.</summary>
    [Fact]
    public void MonthlyCancellationUsesExclusiveBoundary()
    {
        var start = new DateTime(2027, 2, 1, 1, 0, 0, DateTimeKind.Utc);
        Assert.Equal(start, MonthlyBilling.AccessEnd(start, start.AddSeconds(-1)));
        Assert.Equal(start.AddDays(28), MonthlyBilling.AccessEnd(start, start));
        Assert.Equal(start.AddDays(59), MonthlyBilling.AccessEnd(start, start.AddDays(28)));
    }

    /// <summary>Prevents late billing work from generating a cancelled renewal.</summary>
    [Theory]
    [InlineData(true, "861042370086")]
    [InlineData(false, "861042370087")]
    public async Task MonthlyCancellationStopsFutureCyclesEvenWithLateBilling(bool free, string document)
    {
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits(document)), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        const string plan = "../billing/plan";
        const string cancel = plan + "/monthly/cancel";
        var trial = await Call(owner, plan + "/trial", new {});
        var companyId = trial.GetProperty("payerId").GetGuid();
        var trialEndsAt = trial.GetProperty("trialEndsAt").GetDateTime();
        var operationId = Guid.NewGuid();
        await Call(owner, plan + "/monthly", new { operationId, companyId, expectedPrice = 499, trialEndsAt });
        if (!free) await db.ExpireTrial(tenant, true);
        var offer = (await Call(owner, plan)).GetProperty("cancellationOffer");
        var expectedEnd = offer.GetProperty("expectedEnd").GetDateTime();
        if (free) Assert.Equal(trialEndsAt, expectedEnd);
        var body = new { operationId, companyId, expectedEnd };
        await Call(owner, cancel, body with { companyId = Guid.NewGuid() }, 403);
        await Call(owner, cancel, body with { operationId = Guid.NewGuid() }, 404);
        await Call(owner, cancel, body with { expectedEnd = expectedEnd.AddDays(-1) }, 409);
        var replies = await Task.WhenAll(Call(owner, cancel, body), Call(owner, cancel, body));
        Assert.Equal(replies[0].GetRawText(), replies[1].GetRawText());
        var current = await Call(owner, plan);
        Assert.Equal(expectedEnd, current.GetProperty("accessEndsAt").GetDateTime());
        Assert.Equal("empresarial", Value(current, "plan"));
        await Call(owner, "../stores", new { name = "Second" }, 201);
        await db.AdvanceCancelledPlan(tenant);
        await MonthlyBilling.Run(db.Source, actor);
        await MonthlyBilling.Run(db.Source, actor);
        if (!free)
        {
            var blocked = await Call(owner, plan);
            Assert.False(blocked.GetProperty("canSubscribe").GetBoolean());
            await new TenantBilling(db.Session, TimeProvider.System).ApplyApprovedAsync(
                new CompanyScope(tenant, companyId, actor, Guid.NewGuid()),
                blocked.GetProperty("latestInvoice").GetProperty("invoiceId").GetGuid(), "settle-old", "paid-old", 499m);
        }
        var ended = await Call(owner, plan);
        Assert.Equal("essencial", Value(ended, "plan"));
        Assert.Equal(2, ended.GetProperty("usage").GetProperty("stores").GetInt32());
        await Call(owner, "../stores", new { name = "Third" }, 409);
        var scope = new CompanyScope(tenant, companyId, actor, Guid.NewGuid());
        Assert.Equal(free ? 0 : 1, await db.Session.RunAsync(scope, (ctx, ct) => ctx.Set<BillingInvoice>().CountAsync(ct)));
        Assert.True(ended.GetProperty("canSubscribe").GetBoolean());
        Assert.Equal(operationId, ended.GetProperty("previousOperationId").GetGuid());
        await Call(owner, plan + "/monthly/restore", body with {
            expectedEnd = ended.GetProperty("accessEndsAt").GetDateTime()
        }, 409);
        var next = new { operationId = Guid.NewGuid(), previousOperationId = operationId, companyId, expectedPrice = 499m };
        await Call(owner, plan + "/monthly", next with { previousOperationId = Guid.NewGuid() }, 409);
        var confirmed = await Call(owner, plan + "/monthly", next);
        Assert.Equal(confirmed.GetRawText(), (await Call(owner, plan + "/monthly", next)).GetRawText());
        await Call(owner, cancel, body, 404);
        await MonthlyBilling.Run(db.Source, actor);
        Assert.Equal(free ? 1 : 2, await db.Session.RunAsync(scope, (ctx, ct) => ctx.Set<BillingInvoice>().CountAsync(ct)));
        await Call(owner, "../stores", new { name = "Third" }, 201);
        await Call(owner, plan + "/trial", new {}, 409);

        await db.AgeMonthly(tenant, next.operationId);
        await Task.WhenAll(MonthlyBilling.Run(db.Source, actor), MonthlyBilling.Run(db.Source, actor));
        var periods = await db.Session.RunAsync(scope, (ctx, ct) =>
            ctx.Set<MonthlyPeriod>().OrderBy(x => x.Number).ToArrayAsync(ct));
        Assert.Equal(free ? 0 : 1, periods.Count(x => x.OperationId == operationId));
        var renewed = periods.Where(x => x.OperationId == next.operationId).ToArray();
        Assert.Equal(new[] { 0, 1 }, renewed.Select(x => x.Number));
        Assert.Equal(renewed[0].EndsAt, renewed[1].StartsAt);
        Assert.NotEqual(renewed[0].InvoiceId, renewed[1].InvoiceId);
    }

    /// <summary>Binds restoration to its cancellation and prevents a second charge.</summary>
    [Theory]
    [InlineData(false, "861042370088")]
    [InlineData(true, "861042370089")]
    public async Task MonthlyRestoreIsBoundToOneCancellationAndNeverRebills(bool trial, string document)
    {
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits(document)), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        const string plan = "../billing/plan";
        const string cancel = plan + "/monthly/cancel";
        const string restore = plan + "/monthly/restore";
        var offer = trial ? await Call(owner, plan + "/trial", new {}) : await Call(owner, plan);
        var companyId = offer.GetProperty("payerId").GetGuid();
        DateTime? trialEndsAt = trial ? offer.GetProperty("trialEndsAt").GetDateTime() : null;
        var order = new { operationId = Guid.NewGuid(), companyId, trialEndsAt, expectedPrice = 499m };
        var contract = await Call(owner, plan + "/monthly", order);
        var original = (await Call(owner, plan)).GetProperty("cancellationOffer");
        await Call(owner, cancel, original);
        var first = (await Call(owner, plan)).GetProperty("restoreOffer");
        var replies = await Task.WhenAll(Call(owner, restore, first), Call(owner, restore, first));
        Assert.Equal(replies[0].GetRawText(), replies[1].GetRawText());
        await Call(owner, cancel, original);
        var renewed = await Call(owner, plan);
        Assert.Equal(Value(contract, "startsAt"), Value(renewed, "monthlyStartsAt"));
        Assert.Equal("499.00", Value(renewed, "monthlyPrice"));
        var next = renewed.GetProperty("cancellationOffer");
        Assert.Equal(1, next.GetProperty("revision").GetInt32());
        await Call(owner, cancel, next);
        await Call(owner, restore, first);
        var second = (await Call(owner, plan)).GetProperty("restoreOffer");
        Assert.Equal(1, second.GetProperty("revision").GetInt32());
        await Call(owner, restore, second);
        await MonthlyBilling.Run(db.Source, actor);
        var scope = new CompanyScope(tenant, companyId, actor, Guid.NewGuid());
        Assert.Equal(trial ? 0 : 1, await db.Session.RunAsync(scope, (ctx, ct) => ctx.Set<BillingInvoice>().CountAsync(ct)));
    }

    /// <summary>Checks month-end billing against the original local calendar day.</summary>
    [Fact]
    public void MonthlyBoundariesKeepOriginalLocalDay()
    {
        var anchor = new DateTime(2027, 2, 1, 1, 0, 0, DateTimeKind.Utc);
        Assert.Equal(anchor.AddDays(28), MonthlyBilling.Boundary(anchor, 1));
        Assert.Equal(anchor.AddDays(59), MonthlyBilling.Boundary(anchor, 2));
    }
}
