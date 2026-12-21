using Decisao.Api.Billing;
using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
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

    [Fact]
    public void MonthlyBoundariesKeepOriginalLocalDay()
    {
        var anchor = new DateTime(2027, 2, 1, 1, 0, 0, DateTimeKind.Utc);
        Assert.Equal(anchor.AddDays(28), MonthlyBilling.Boundary(anchor, 1));
        Assert.Equal(anchor.AddDays(59), MonthlyBilling.Boundary(anchor, 2));
    }
}
