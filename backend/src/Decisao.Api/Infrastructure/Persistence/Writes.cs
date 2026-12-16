using Decisao.Api.Common.Security;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// A write of the API: one transaction (one audit revision), holding a write slot of the
/// company (TENANT_WRITE_MAX_CONCURRENT) for a company write. The scope sees the tenant
/// of the write from then on.
/// </summary>
public sealed class Writes(AppDbContext db, WriteSlots slots)
{
    public async Task<Write> Begin(string tenantId, Guid? actor, CancellationToken ct = default)
    {
        IDisposable? slot = null;
        if (tenantId.Length > 0)
        {
            slot = await slots.Take(tenantId, ct);
        }
        try
        {
            db.Tenant.Set(tenantId, actor);
            db.Tenant.Touched.Clear();
            var tx = await db.Sql.Begin(ct: ct);
            return new Write(db, tx, slot);
        }
        catch
        {
            slot?.Dispose();
            throw;
        }
    }

    /// <summary>A write of the global tables only (users, tokens)</summary>
    public Task<Write> BeginGlobal(Guid? actor, CancellationToken ct = default) => Begin("", actor, ct);
}

public sealed class Write(AppDbContext db, SqlTransaction tx, IDisposable? slot) : IAsyncDisposable
{
    public AppDbContext Db => db;

    /// <summary>
    /// Writes the audit recorded so far (the revision of the write, its records), the notice of
    /// the synced tables changed, and commits
    /// </summary>
    public async Task Commit(CancellationToken ct = default)
    {
        await Audit(ct);
        // What the write changed of what the offline clients keep, told to their streams by the commit
        if (db.Tenant.HasTenant && db.Tenant.Touched.Count > 0)
        {
            await Sync.SyncedTables.Notify(db.Sql, db.CurrentTenantId, db.Tenant.Touched, ct);
            db.Tenant.Touched.Clear();
        }
        await tx.Commit(ct);
    }

    /// <summary>The audit of the write: one revision (Envers), a record per root, the last snapshot</summary>
    private async Task Audit(CancellationToken ct)
    {
        var trail = db.Audit;
        if (!trail.HasPending || !db.Tenant.HasTenant)
        {
            return;
        }
        var first = trail.Revision is null;
        var (added, changed) = trail.Flush(db.CurrentTenantId, db.Tenant.ActorId);
        if (first)
        {
            await db.Sql.Insert(trail.Revision!, ct);
        }
        foreach (var record in added)
        {
            record.RevisionId = trail.Revision!.Id;
        }
        await db.Sql.InsertMany(added, ct);
        await db.Sql.UpdateMany(changed, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await tx.DisposeAsync();
        slot?.Dispose();
    }
}
