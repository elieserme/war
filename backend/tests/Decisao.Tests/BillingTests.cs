using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

/// <summary>Uses the database fixture to exercise competing license reservations and payment retries.</summary>
public sealed class BillingTests(Database db) : IClassFixture<Database>
{
    /// <summary>Races reservations for a single seat and replays approval notifications.</summary>
    [Fact]
    public async Task RaceForLastSeatAndDeduplicateProviderApproval()
    {
        var payer = db.Scope(db.TenantId);
        var sibling = db.Scope(db.TenantId);
        var invoice = Ids.New();
        await db.Session.RunAsync(payer, (ctx, _) =>
        {
            ctx.Add(new Company(payer.TenantId, payer.CompanyId, "00000000051", "Demo"));
            ctx.Add(new Subscription(payer.TenantId, Ids.New(), 2));
            ctx.Add(new BillingInvoice(payer.TenantId, payer.CompanyId, invoice, 49.90m));
            return Task.FromResult(true);
        });
        await db.Session.RunAsync(sibling, (ctx, _) =>
        {
            ctx.Add(new Company(sibling.TenantId, sibling.CompanyId, "00000000052", "Demo"));
            return Task.FromResult(true);
        });

        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Connection)
            { MaxPoolSize = 4 }.ConnectionString);
        var billing = new TenantBilling(new CompanySession(source), TimeProvider.System);
        var end = DateTime.UtcNow.AddDays(7);
        Assert.True(await billing.ReserveAsync(payer, payer.ActorId, end));
        Assert.True(await billing.ReserveAsync(sibling, payer.ActorId, end));
        var a = Ids.New();
        var b = Ids.New();
        var results = await Task.WhenAll(billing.ReserveAsync(payer, a, end), billing.ReserveAsync(sibling, b, end));
        Assert.Single(results, x => x);
        Assert.True(await billing.ReserveAsync(sibling, results[0] ? a : b, end.AddDays(1)));

        // Submits a test provider event with a selectable payment identity.
        Task<Guid> Notify(string notice, string payment = "pay-1", decimal amount = 49.90m) =>
            billing.ApplyApprovedAsync(payer, invoice, notice, payment, amount);
        await Assert.ThrowsAsync<PaymentConflict>(() => Notify("event-1", amount: 49.91m));
        var payments = await Task.WhenAll(Notify("event-1"), Notify("event-1"));
        Assert.Equal(payments[0], payments[1]);
        Assert.Equal(payments[0], await Notify("event-2"));
        await Assert.ThrowsAsync<PaymentConflict>(() => Notify("event-1", "pay-2"));

        foreach (var scope in new[] { payer, sibling, db.Scope(db.SecondTenantId) })
            await db.Session.RunAsync(scope, async (ctx, ct) =>
            {
                Assert.Equal(scope.TenantId == payer.TenantId ? 2 : 0,
                    await ctx.Set<SeatReservation>().IgnoreQueryFilters().CountAsync(ct));
                Assert.Equal(scope == payer ? 1 : 0, await ctx.Set<ApprovedPayment>().IgnoreQueryFilters().CountAsync(ct));
                Assert.Equal(scope == payer ? 1 : 0, await ctx.Set<BillingInvoice>().IgnoreQueryFilters().CountAsync(ct));
                return true;
            });
    }
}
