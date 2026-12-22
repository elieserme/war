using Decisao.Api.Auth;
using Decisao.Api.Billing;
using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks the exact instant at which monthly grace expires.</summary>
    [Fact]
    public void MonthlyGraceLastsExactlySevenDays()
    {
        var due = new DateTime(2026, 12, 31, 23, 47, 0, DateTimeKind.Utc);
        Assert.Equal("current", BillingAccess.At(null, due).Status);
        Assert.Equal("grace", BillingAccess.At(due, due).Status);
        Assert.Equal("grace", BillingAccess.At(due, due.AddDays(7).AddTicks(-1)).Status);
        Assert.True(BillingAccess.At(due, due.AddDays(7)).Blocked);
    }

    /// <summary>Checks that overdue access stays read-only until every blocking invoice is paid.</summary>
    [Fact]
    public async Task MonthlyHoldPreservesReadsAndReleasesOnlyAfterAllOverdueInvoicesSettle()
    {
        const string plan = "../billing/plan";
        const string access = "../billing/access";
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits("861042370090")), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        var companyId = (await Call(owner, plan)).GetProperty("payerId").GetGuid();
        var scope = new CompanyScope(tenant, companyId, actor, Guid.NewGuid());
        var order = new { operationId = Guid.NewGuid(), companyId, expectedPrice = 499 };
        var contract = await Call(owner, plan + "/monthly", order);
        var grace = await Call(owner, access);
        Assert.Equal("grace", Value(grace, "status"));
        Assert.Equal(Value(contract, "startsAt"), Value(grace, "dueAt"));
        await Call(owner, "../stores", new { name = "Second" }, 201);
        var sibling = Cnpj.WithDigits("861042370092");
        await AddSiblingCompany(actor, sibling, users: null);
        var roleIds = new[] { Id((await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller")) };
        var email = Email("monthly-hold");
        await Call(owner, "../users/invitations", new { email, roleIds }, 201);
        var invitation = "invitations/" + await Link(email, "invite") + "/accept";
        var identity = new { name = "Reserved", password = Password };
        using var invited = Client();
        await db.AgeMonthly(tenant);
        await MonthlyBilling.Run(db.Source, actor);
        var invoices = await db.Session.RunAsync(scope, (ctx, ct) =>
            ctx.Set<MonthlyPeriod>().OrderBy(x => x.Number).ToListAsync(ct));
        Assert.Equal(2, invoices.Count);
        var hold = await Call(owner, access);
        Assert.Equal("read_only", Value(hold, "status"));
        Assert.Equal(invoices[0].StartsAt, hold.GetProperty("dueAt").GetDateTime());
        await Call(owner, "me");
        await Call(invited, invitation, identity, 423);
        var store = new { name = "Third" };
        Assert.Equal("billing_read_only", Value(await Call(owner, "../stores", store, 423), "code"));
        Assert.Equal(2, (await Call(owner, "../stores")).GetArrayLength());
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = sibling }));
        Assert.Equal("read_only", Value(await Call(owner, access), "status"));
        await Call(owner, "../stores", store, 423);
        var siblingPlan = await Call(owner, plan);
        Assert.DoesNotContain(invoices[0].InvoiceId.ToString(), siblingPlan.GetRawText());
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = Cnpj.WithDigits("861042370090") }));
        using var other = Client();
        Use(other, await Call(other, "signup", Signup(Cnpj.WithDigits("861042370091")), 201));
        Assert.Equal("current", Value(await Call(other, access), "status"));
        var cancel = (await Call(owner, plan)).GetProperty("cancellationOffer");
        await Call(owner, plan + "/monthly/cancel", cancel);
        await Call(owner, plan + "/monthly/restore", cancel, 423);
        var billing = new TenantBilling(db.Session, TimeProvider.System);
        await billing.ApplyApprovedAsync(scope, invoices[1].InvoiceId, "event-new", "payment-new", 499m);
        await Call(owner, "../stores", store, 423);
        var outstanding = (await Call(owner, plan)).GetProperty("outstandingInvoice");
        Assert.Equal(invoices[0].InvoiceId, outstanding.GetProperty("invoiceId").GetGuid());
        await billing.ApplyApprovedAsync(scope, invoices[0].InvoiceId, "event-original", "payment-original", 499m);
        Assert.Equal("current", Value(await Call(owner, access), "status"));
        await Call(owner, plan + "/monthly/restore", cancel);
        await Call(owner, "../stores", store, 201);
        Use(invited, await Call(invited, invitation, identity));
        await Call(invited, "me");
    }
}
