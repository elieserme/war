using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>The hourly cleanup: tokens and invitations expired for more than 7 days (02 §12), and the retention of the contact form</summary>
public static class Cleanup
{
    public const long CleanupLock = 1_002;

    /// <summary>false when another replica holds the lock</summary>
    public static async Task<bool> Run(AppDbContext db, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Sql.Scalar<bool>($"select pg_try_advisory_xact_lock({CleanupLock})", ct))
        {
            return false;
        }
        await db.Sql.Execute($"""
            -- all-tenants
            delete from refresh_token where expires_at < now() - interval '7 days'
            """, ct);
        await db.Sql.Execute($"""
            -- all-tenants
            delete from password_reset_token where expires_at < now() - interval '7 days'
            """, ct);
        await db.Sql.Execute($"""
            -- all-tenants
            update invitation set status = 'expired' where status = 'pending' and expires_at < now()
            """, ct);
        // Accepted and revoked invitations stay, as the record of who joined or was turned away
        await db.Sql.Execute($"""
            -- all-tenants
            delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'
            """, ct);
        // The retention of the contact form: the IP after 6 months, the message (its replies
        // cascade) 12 months after it was last answered or closed
        await db.Sql.Execute($"""
            update contact_message set ip = null where ip is not null and created_at < now() - interval '6 months'
            """, ct);
        await db.Sql.Execute($"""
            delete from contact_message
            where greatest(last_activity_at, coalesce(closed_at, last_activity_at)) < now() - interval '12 months'
            """, ct);
        await db.Sql.Execute($"""
            delete from email_outbox where template in ('contact_received', 'contact_reply')
                and status <> 'pending' and created_at < now() - interval '12 months'
            """, ct);
        // The audit rows stay, as the record of what the operators did, without the address
        await db.Sql.Execute($"""
            update platform_audit a set data = a.data - 'email'
            where a.target_type = 'contact_message' and a.data ? 'email'
                and not exists (select 1 from contact_message c where c.id::text = a.target_id)
            """, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
