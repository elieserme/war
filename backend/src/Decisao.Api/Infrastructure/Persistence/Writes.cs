using Decisao.Api.Common.Security;
using Microsoft.EntityFrameworkCore.Storage;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// A write of the API: one transaction (one audit revision), holding a write slot of the
/// company (TENANT_WRITE_MAX_CONCURRENT) for a company write. The context sees the tenant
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
            var tx = await db.Database.BeginTransactionAsync(ct);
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

public sealed class Write(AppDbContext db, IDbContextTransaction tx, IDisposable? slot) : IAsyncDisposable
{
    public AppDbContext Db => db;

    /// <summary>Saves the changes of the context, inside the transaction</summary>
    public Task Save(CancellationToken ct = default) => db.SaveChangesAsync(ct);

    public async Task Commit(CancellationToken ct = default)
    {
        await db.SaveChangesAsync(ct);
        // What the write changed of what the offline clients keep, told to their streams by the commit
        if (db.CurrentTenantId.Length > 0 && db.Tenant.Touched.Count > 0)
        {
            await Sync.SyncedTables.Notify(db, db.CurrentTenantId, db.Tenant.Touched, ct);
            db.Tenant.Touched.Clear();
        }
        await tx.CommitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        await tx.DisposeAsync();
        slot?.Dispose();
    }
}
