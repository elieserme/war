using Decisao.Api.Common;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.SalesOrders;

/// <summary>
/// The quotes past their validity become expired (04 §11.3), every hour, in every company. A
/// direct update: it makes no revision, as a job of the system. One company at a time, as
/// the row level security only shows the rows of the company of the session.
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
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(ct);
        var previous = (db.Tenant.TenantId, db.Tenant.ActorId);
        var expired = 0;
        try
        {
            foreach (var company in companies)
            {
                db.Tenant.Set(company, null);
                expired += await db.Database.ExecuteSqlAsync($"""
                    update sales_order set status = 'expired', updated_at = {now}
                    where tenant_id = {company} and status = 'quote' and valid_until < {today}
                    """, ct);
            }
        }
        finally
        {
            db.Tenant.Set(previous.TenantId, previous.ActorId);
        }
        await tx.CommitAsync(ct);
        return expired;
    }
}
