using Decisao.Api.Common;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>
/// The quotes past their validity become expired (04 §11.3), every hour, in every company. A
/// direct update: it makes no revision, as a job of the system.
/// </summary>
public static class QuoteExpiry
{
    /// <summary>The advisory lock of the expiry of the quotes</summary>
    public const long ExpiryLock = 1101;

    public static async Task<int> Run(AppDbContext db, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database.SqlQuery<bool>($"select pg_try_advisory_xact_lock({ExpiryLock}) as \"Value\"").SingleAsync(ct);
        if (!locked)
        {
            return 0;
        }
        // As the day ends in São Paulo
        var today = Clock.Today();
        var now = Clock.Now();
        var companies = await db.Database.SqlQuery<string>($"""
            -- all-tenants
            update sales_order set status = 'expired', updated_at = {now} where status = 'quote' and valid_until < {today}
            returning tenant_id
            """).ToListAsync(ct);
        var expired = companies.Count;
        // The offline clients of each company hear of it
        foreach (var company in companies.Distinct())
        {
            await Infrastructure.Sync.SyncedTables.Notify(db, company, ["sales_order"], ct);
        }
        await tx.CommitAsync(ct);
        return expired;
    }
}
