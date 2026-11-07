using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Api.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Writes the audit of the request in the save that changes the records: the audit_revision
/// (once per context) and an audit_record per root recorded in the <see cref="AuditTrail"/> of
/// the context. A singleton, as the options of the context are built once.
/// </summary>
public sealed class AuditInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void Apply(DbContext? context)
    {
        if (context is not AppDbContext { Audit: var trail } db || !trail.HasPending || !db.Tenant.HasTenant)
        {
            return;
        }
        var first = trail.Revision is null;
        var added = trail.Flush(db.Tenant.TenantId, db.Tenant.ActorId);
        if (first)
        {
            db.AuditRevisions.Add(trail.Revision!);
        }
        else
        {
            db.AuditRecords.AddRange(added);
        }
    }
}
