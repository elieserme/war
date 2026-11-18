using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>The hourly cleanup: tokens and invitations expired for more than 7 days (02 §12)</summary>
public static class Cleanup
{
    public const long CleanupLock = 1_002;

    /// <summary>false when another replica holds the lock</summary>
    public static async Task<bool> Run(AppDbContext db, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_xact_lock({CleanupLock}) as \"Value\"").SingleAsync(ct))
        {
            return false;
        }
        await db.Database.ExecuteSqlAsync($"""
            -- all-tenants
            delete from refresh_token where expires_at < now() - interval '7 days'
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            -- all-tenants
            delete from password_reset_token where expires_at < now() - interval '7 days'
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            -- all-tenants
            update invitation set status = 'expired' where status = 'pending' and expires_at < now()
            """, ct);
        // Accepted and revoked invitations stay, as the record of who joined or was turned away
        await db.Database.ExecuteSqlAsync($"""
            -- all-tenants
            delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'
            """, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
