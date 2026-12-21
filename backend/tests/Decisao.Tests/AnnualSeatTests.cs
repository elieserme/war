using System.Globalization;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed class AnnualSeatChargeTests
{
    /// <summary>Checks proration across real calendar boundaries and cent rounding after multiplication.</summary>
    [Fact]
    public void UsesActualCycleLengthAndRoundsOnlyTheExtendedTotal()
    {
        var start = new DateOnly(2024, 1, 1);
        var renewal = start.AddYears(1);
        var first = AnnualSeatCharge.Calculate(start, renewal, start, 2, 366m);
        Assert.Equal(366, first.CycleDays);
        Assert.Equal(732m, first.Total);
        var leap = AnnualSeatCharge.Calculate(start, renewal, new DateOnly(2024, 2, 29), 2, 366m);
        Assert.Equal(307, leap.RemainingDays);
        Assert.Equal(614m, leap.Total);
        var last = AnnualSeatCharge.Calculate(start, renewal, renewal.AddDays(-1), 3, 1.83m);
        Assert.Equal(1, last.RemainingDays);
        Assert.Equal(0.02m, last.Total);
        Assert.Equal(0.01m, AnnualSeatCharge.Calculate(start, renewal, renewal.AddDays(-1), 1, 1.83m).Total);
        Assert.Equal(0m, AnnualSeatCharge.Calculate(start, renewal, renewal.AddDays(-1), 1, 0.01m).Total);
        var normal = AnnualSeatCharge.Calculate(renewal, renewal.AddYears(1), renewal.AddDays(365 - 30), 2, 365m);
        Assert.Equal(365, normal.CycleDays);
        Assert.Equal(60m, normal.Total);
    }

    /// <summary>Rejects activations outside the priced interval and invalid pricing terms.</summary>
    [Fact]
    public void RejectsOutsideCycleAndInvalidTerms()
    {
        var start = new DateOnly(2024, 2, 29);
        var renewal = new DateOnly(2025, 2, 28);
        Assert.Equal(1, AnnualSeatCharge.Calculate(start, renewal, renewal.AddDays(-1), 1, 365m).RemainingDays);
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnualSeatCharge.Calculate(start, renewal, renewal, 1, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnualSeatCharge.Calculate(start, renewal, start.AddDays(-1), 1, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnualSeatCharge.Calculate(start, renewal, start, 0, 5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnualSeatCharge.Calculate(start, renewal, start, 1, 5.001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => AnnualSeatCharge.Calculate(start, renewal.AddMonths(1), start, 1, 5m));
    }
}

public sealed partial class IdentityTests
{
    /// <summary>Prepares a tenant with an annual payer for capacity tests.</summary>
    private async Task<Guid> AnnualPayer(Guid actor, string document)
    {
        Guid payer;
        await using (var conn = await db.Source.OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Parameters.AddWithValue("actor", actor);
            cmd.CommandText = "SELECT set_config('app.actor_id',@actor::text,true)";
            await cmd.ExecuteNonQueryAsync();
            cmd.Parameters.AddWithValue("doc", document);
            cmd.CommandText = "SELECT company_id FROM identity.company_user WHERE document=@doc";
            payer = Assert.IsType<Guid>(await cmd.ExecuteScalarAsync());
            await tx.CommitAsync();
        }
        return payer;
    }

    /// <summary>Checks that expiration of extra seats blocks new occupancy without evicting existing users.</summary>
    [Fact]
    public async Task AnnualSeatRenewalPreservesAccessAndReservationsUntilNewPurchase()
    {
        var document = Cnpj.WithDigits("861042370034");
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(document), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        var payer = await AnnualPayer(actor, document);
        var scope = new CompanyScope(tenant, payer, actor, Ids.New());
        const string invite = "../users/invitations";
        const string orders = "../billing/annual-seats";
        var roleIds = new[] { Id((await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller")) };
        // Completes acceptance for a reserved invitation.
        async Task Accept(HttpClient client, string email)
        {
            var token = await Link(email, "invite");
            Use(client, await Call(client, "invitations/" + token + "/accept", new { name = "Guest", password = Password }));
        }
        using var existing = Client();
        using var pending = Client();
        var activeEmail = Email("renew-active");
        await db.ProvisionTestPlan(tenant, 3);
        var reserved = Email("renew-reserved");
        await Call(owner, invite, new { email = activeEmail, roleIds }, 201);
        await Accept(existing, activeEmail);
        await Call(owner, invite, new { email = reserved, roleIds }, 201);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Sao_Paulo"));
        var start = today.AddDays(-5);
        var previous = start.AddYears(-1);
        await db.ProvisionTestPlan(tenant, 1);
        await db.Session.RunAsync(scope, async (ctx, ct) => {
            await ctx.Database.ExecuteSqlAsync($"SELECT set_config('app.actor_id', {actor.ToString()}, true)", ct);
            ctx.Add(new AnnualSeatCycle(tenant, payer, previous, start, 0.01m));
            ctx.Add(new SeatAddon(tenant, payer, Ids.New(), previous, start, start.AddDays(-1), 3, null));
            ctx.Add(new AnnualSeatCycle(tenant, payer, start, start.AddYears(1), 120m));
            return true;
        });
        await Call(existing, "me");
        var extra = new { email = Email("renew-extra"), roleIds };
        await Call(owner, invite, extra, 409);
        await Accept(pending, reserved);
        await Call(pending, "me");
        var quote = await Call(owner, orders + "/quote?quantity=3");
        Assert.Equal("120.00", Value(quote, "annualUnitPrice"));
        Assert.Single((await Call(owner, orders + "/history")).GetProperty("items").EnumerateArray());
        await Call(owner, invite, extra, 409);
        await Call(owner, orders, new { operationId = Ids.New(), quantity = 3, activationDate = today,
            renewalDate = start.AddYears(1), annualUnitPrice = "120.00", expectedTotal = Value(quote, "total") });
        await Call(owner, invite, extra, 201);
    }

    /// <summary>Exercises purchase retries and consumption of tenant capacity by another company.</summary>
    [Fact]
    public async Task AnnualSeatOrderIsScopedIdempotentAndAvailableToSiblingInvitations()
    {
        var document = Cnpj.WithDigits("861042370031");
        var sibling = Cnpj.WithDigits("861042370032");
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(document), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        await AddSiblingCompany(actor, sibling, users: 1);
        var payer = await AnnualPayer(actor, document);
        var scope = new CompanyScope(tenant, payer, actor, Ids.New());
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Sao_Paulo"));
        var start = today.AddMonths(-3);
        var renewal = start.AddYears(1);
        var price = renewal.DayNumber - start.DayNumber;
        await db.Session.RunAsync(scope, (ctx, _) => {
            ctx.Add(new AnnualSeatCycle(tenant, payer, start, renewal, price));
            return Task.FromResult(true);
        });
        const string orders = "../billing/annual-seats";
        const string history = orders + "/history";
        const string quote = orders + "/quote?quantity=1";
        const string invite = "../users/invitations";
        // Loads grantable role IDs for the seat invitation.
        async Task<Guid[]> Roles() => [Id((await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller"))];
        await Call(owner, invite, new { email = Email("limit-before"), roleIds = await Roles() }, 409);
        var preview = await Call(owner, quote);
        Assert.Empty((await Call(owner, history)).GetProperty("items").EnumerateArray());
        var total = renewal.DayNumber - today.DayNumber;
        Assert.Equal(total.ToString("F2", CultureInfo.InvariantCulture), Value(preview, "total"));
        Assert.Equal(renewal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Value(preview, "renewalDate"));
        var order = new { operationId = Ids.New(), quantity = 1, activationDate = today,
            renewalDate = renewal, annualUnitPrice = Value(preview, "annualUnitPrice"), expectedTotal = Value(preview, "total") };
        await Call(owner, orders, order with { expectedTotal = "0.00" }, 409);
        await Call(owner, orders, order with { activationDate = today.AddDays(-1) }, 409);
        await Call(owner, orders, order with { quantity = 0 }, 422);
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = sibling }));
        await Call(owner, orders, order, 409);
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = document }));
        var replies = await Task.WhenAll(Call(owner, orders, order), Call(owner, orders, order));
        Assert.Equal(replies[0].GetRawText(), replies[1].GetRawText());
        var open = Assert.Single((await Call(owner, history)).GetProperty("items").EnumerateArray());
        Assert.Equal("open", Value(open, "status"));
        Assert.Equal(Value(preview, "total"), Value(open, "total"));
        Assert.Equal(total, open.GetProperty("remainingDays").GetInt32());
        var billing = new TenantBilling(db.Session, TimeProvider.System);
        await billing.ApplyApprovedAsync(scope, open.GetProperty("invoiceId").GetGuid(), "annual-event", "annual-payment", total);
        var paid = Assert.Single((await Call(owner, history)).GetProperty("items").EnumerateArray());
        Assert.Equal("paid", Value(paid, "status"));
        Assert.Equal(order.operationId, paid.GetProperty("operationId").GetGuid());
        Assert.True(paid.GetProperty("paidAt").TryGetDateTime(out _));
        await Call(owner, history + "?after=" + Ids.New(), status: 422);
        await Call(owner, orders, order with { quantity = 2 }, 409);
        await db.Session.RunAsync(scope, async (ctx, ct) => {
            var bill = await ctx.Set<BillingInvoice>().SingleAsync(ct);
            Assert.Equal((decimal)total, bill.Total);
            Assert.Equal(bill.Id, replies[0].GetProperty("invoiceId").GetGuid());
            Assert.Equal(1, (await ctx.Set<SeatAddon>().SingleAsync(ct)).Quantity);
            Assert.Equal(0L, await ctx.Database.SqlQuery<long>(
                $"SELECT saas.additional_seats({renewal}) AS \"Value\"").SingleAsync(ct));
            return true;
        });
        foreach (var other in new[] { db.Scope(tenant), db.Scope(db.SecondTenantId) })
            await db.Session.RunAsync(other, async (ctx, ct) =>
            {
                Assert.Empty(await ctx.Set<AnnualSeatCycle>().IgnoreQueryFilters().ToListAsync(ct));
                Assert.Empty(await ctx.Set<SeatAddon>().IgnoreQueryFilters().ToListAsync(ct));
                Assert.Equal(other.TenantId == tenant ? 1L : 0L, await ctx.Database.SqlQuery<long>(
                    $"SELECT saas.additional_seats({today}) AS \"Value\"").SingleAsync(ct));
                return true;
            });
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = sibling }));
        var email = Email("annual-seat");
        await Call(owner, history, status: 404);
        await Call(owner, invite, new { email, roleIds = await Roles() }, 201);
        await Call(owner, invite, new { email = Email("limit-after"), roleIds = await Roles() }, 409);
        var invoice = open.GetProperty("invoiceId").GetGuid();
        await Assert.ThrowsAsync<PaymentConflict>(() => billing.ApplyFullRefundAsync(scope, invoice, "bad", "annual-payment", total + 1));
        await billing.ApplyRefundAsync(scope, invoice, "annual-partial", "annual-payment", total, total - 0.01m);
        await db.Session.RunAsync(db.Scope(tenant), async (ctx, ct) => {
            Assert.Empty(await ctx.Set<RefundCredit>().IgnoreQueryFilters().ToListAsync(ct));
            Assert.Equal(1L, await ctx.Database.SqlQuery<long>(
                $"SELECT saas.additional_seats({today}) AS \"Value\"").SingleAsync(ct));
            return true;
        });
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = document }));
        var partial = Assert.Single((await Call(owner, history)).GetProperty("items").EnumerateArray());
        Assert.Equal("partially_refunded", Value(partial, "status"));
        Assert.Equal((total - 0.01m).ToString("F2", CultureInfo.InvariantCulture), Value(partial, "refundedAmount"));
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = sibling }));
        await billing.ApplyFullRefundAsync(scope, invoice, "annual-refund", "annual-payment", total);
        await billing.ApplyFullRefundAsync(scope, invoice, "annual-retry", "annual-payment", total);
        await db.Session.RunAsync(db.Scope(tenant), async (ctx, ct) => {
            Assert.Empty(await ctx.Set<PaymentRefund>().IgnoreQueryFilters().ToListAsync(ct));
            Assert.Equal(0L, await ctx.Database.SqlQuery<long>(
                $"SELECT saas.additional_seats({today}) AS \"Value\"").SingleAsync(ct));
            return true;
        });
        using var seller = Client();
        Use(seller, await Call(seller, "invitations/" + await Link(email, "invite") + "/accept",
            new { name = "Seller", password = Password }));
        await Call(seller, orders, order, 403);
        await Call(seller, history, status: 403);
        await Call(seller, "me");
        await Call(owner, invite, new { email = Email("after-refund"), roleIds = await Roles() }, 409);
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = document }));
        var refunded = Assert.Single((await Call(owner, history)).GetProperty("items").EnumerateArray());
        Assert.Equal("refunded", Value(refunded, "status"));
        Assert.Equal(Value(paid, "total"), Value(refunded, "refundedAmount"));
        Assert.Equal(Value(paid, "total"), Value(refunded, "total"));
        Assert.NotNull(refunded.GetProperty("refundedAt").GetString());
        for (var n = 0; n < 10; n++)
            await Call(owner, orders, order with { operationId = Ids.New() });
        await db.Session.RunAsync(scope, async (ctx, ct) => {
            await ctx.Database.ExecuteSqlAsync($"SELECT set_config('app.actor_id', {actor.ToString()}, true)", ct);
            var oldStart = start.AddYears(-2);
            var oldEnd = oldStart.AddYears(1);
            ctx.Add(new AnnualSeatCycle(tenant, payer, oldStart, oldEnd, 0.01m));
            ctx.Add(new SeatAddon(tenant, payer, Ids.New(), oldStart, oldEnd, oldEnd.AddDays(-1), 1, null));
            return true;
        });
        var firstPage = await Call(owner, history);
        var secondPage = await Call(owner, history + "?after=" + firstPage.GetProperty("next").GetString());
        var firstRows = firstPage.GetProperty("items").EnumerateArray().ToArray();
        var lastRows = secondPage.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(10, firstRows.Length);
        Assert.Equal(2, lastRows.Length);
        Assert.Equal(12, firstRows.Concat(lastRows).Select(x => x.GetProperty("operationId").GetGuid()).Distinct().Count());
        Assert.Equal("no_charge", lastRows[1].GetProperty("status").GetString());
        Assert.Equal("0.00", lastRows[1].GetProperty("total").GetString());
        Assert.Null(secondPage.GetProperty("next").GetString());

        var reviewInvoice = firstRows.First(x => Value(x, "status") == "open").GetProperty("invoiceId").GetGuid();
        Assert.Null(await billing.ApplyFullRefundAsync(scope, reviewInvoice, "review", "review-pay", total));
        // Checks the remaining capacity and expected review state together.
        async Task CheckReview(long capacity, string? pending)
        {
            var page = await Call(owner, history);
            var row = page.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("invoiceId").GetGuid() == reviewInvoice);
            Assert.Equal(pending, row.GetProperty("pendingRefundAmount").GetString());
            Assert.Equal(pending == null ? "refunded" : "open", Value(row, "status"));
            await db.Session.RunAsync(db.Scope(tenant), async (ctx, ct) => {
                Assert.Empty(await ctx.Set<RefundNotice>().IgnoreQueryFilters().ToListAsync(ct));
                Assert.Equal(capacity, await ctx.Database.SqlQuery<long>(
                    $"SELECT saas.additional_seats({today}) AS \"Value\"").SingleAsync(ct));
                return true;
            });
        }
        await CheckReview(10, order.expectedTotal);
        await Task.WhenAll(billing.ApplyApprovedAsync(scope, reviewInvoice, "confirm-review", "review-pay", total),
            billing.ApplyApprovedAsync(scope, reviewInvoice, "confirm-retry", "review-pay", total));
        await CheckReview(9, null);
        const string reviews = "../billing/refund-reviews";
        Assert.Empty((await Call(owner, reviews)).EnumerateArray());
        await Call(seller, reviews, status: 403);
        Assert.Null(await billing.ApplyFullRefundAsync(scope, reviewInvoice, "review-mismatch", "other-review", total));

        var third = db.Scope(tenant) with { ActorId = actor };
        await db.Session.RunAsync(third, (ctx, _) => {
            ctx.Add(new Company(tenant, third.CompanyId, Cnpj.WithDigits("861042370033"), "Third"));
            return Task.FromResult(true);
        });
        await Call(owner, orders, order with { operationId = Ids.New() }, 403);
        await Call(owner, history, status: 403);
        var pendingReview = Assert.Single((await Call(owner, reviews)).EnumerateArray());
        Assert.Equal(reviewInvoice, pendingReview.GetProperty("invoiceId").GetGuid());
        Assert.Equal($"{tenant:D}/{payer:D}/{reviewInvoice:D}", Value(pendingReview, "reviewReference"));
        Assert.False(pendingReview.TryGetProperty("paymentId", out _));
        await VerifyPlatformReview(owner, scope, reviewInvoice, total);
        Assert.Empty((await Call(owner, reviews)).EnumerateArray());
    }
}
