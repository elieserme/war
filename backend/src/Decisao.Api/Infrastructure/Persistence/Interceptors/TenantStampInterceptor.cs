using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Api.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Before a save: a new company row takes the tenant of the request (a row of another company
/// is refused), and the stamps are set (created_* on insert, updated_* on every change, with
/// the same instant for the whole save, as the transactions of the Go API)
/// </summary>
public sealed class TenantStampInterceptor : SaveChangesInterceptor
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
        if (context is not AppDbContext db)
        {
            return;
        }
        var tenant = db.Tenant;
        var now = Clock.Now();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }
            if (entry.Entity is ITenantEntity row)
            {
                if (entry.State == EntityState.Added && row.TenantId.Length == 0)
                {
                    row.TenantId = tenant.TenantId;
                }
                if (row.TenantId.Length == 0 || row.TenantId != tenant.TenantId)
                {
                    throw new InvalidOperationException(
                        $"{entry.Metadata.ClrType.Name} of company '{row.TenantId}' saved for '{tenant.TenantId}'");
                }
            }
            if (entry.Entity is not IAuditable stamped || entry.State == EntityState.Deleted)
            {
                continue;
            }
            if (entry.State == EntityState.Added)
            {
                stamped.CreatedAt = now;
                stamped.CreatedBy = tenant.ActorId;
                stamped.UpdatedAt = now;
                stamped.UpdatedBy = tenant.ActorId;
            }
            else
            {
                entry.Property(nameof(IAuditable.CreatedAt)).IsModified = false;
                entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
                stamped.UpdatedAt = now;
                stamped.UpdatedBy = tenant.ActorId;
            }
        }
    }
}
