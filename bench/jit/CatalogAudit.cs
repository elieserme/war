using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Decisao.Core.Api.Infrastructure.Data;

internal sealed class BrandEvent
{
    public Guid tenant_id { get; init; }
    public Guid company_uuid { get; init; }
    public Guid user_id { get; init; }
    public Guid id { get; init; } = Guid.CreateVersion7();
    public string entity_name { get; init; } = "Brand";
    public required string entity_id { get; init; }
    public required string action { get; init; }
    public string? old_values { get; init; }
    public string? new_values { get; init; }
    public DateTimeOffset created_at { get; init; }
}

internal sealed class CatalogAudit : SaveChangesInterceptor
{
    internal static readonly CatalogAudit Instance = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result) =>
        throw new InvalidOperationException("Only audited async saves are supported.");

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData data,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var db = (CatalogContext)data.Context!;
        var tx = db.Writer ?? throw new InvalidOperationException();
        if (tx.Account != db.Tenant || tx.Branch != db.Company || db.Database.CurrentTransaction is null ||
            db.Tenant == Guid.Empty || db.Company == Guid.Empty || tx.ActorId == Guid.Empty)
            throw new InvalidOperationException("Missing scope.");
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToArray())
        {
            if (entry.Entity is not CatalogRow row || row.tenant_id != db.Tenant || row.company_uuid != db.Company ||
                entry.OriginalValues.GetValue<Guid>("tenant_id") != db.Tenant ||
                entry.OriginalValues.GetValue<Guid>("company_uuid") != db.Company)
                throw new InvalidOperationException("Invalid scope.");
            var added = entry.State == EntityState.Added;
            var deleted = entry.State == EntityState.Deleted;
            if (deleted)
            {
                entry.State = EntityState.Unchanged;
                row.deleted_at = tx.Now;
                row.updated_at = tx.Now;
                row.updated_by = tx.ActorId;
            }
            if (row is not BrandRow) continue;
            var restored = entry.OriginalValues["deleted_at"] is not null && row.deleted_at is null;
            db.Add(new BrandEvent
            {
                tenant_id = db.Tenant, company_uuid = db.Company, created_at = DateTimeOffset.UtcNow,
                user_id = tx.ActorId, entity_id = row.id.ToString(),
                action = added ? "create" : deleted ? "delete" : restored ? "restore" : "update",
                old_values = added ? null : Snapshot(entry.OriginalValues),
                new_values = Snapshot(entry.CurrentValues)
            });
        }
        return ValueTask.FromResult(result);
    }

    private static string Snapshot(PropertyValues row) => JsonSerializer.Serialize(new
    {
        id = row["id"], tenant_id = row["tenant_id"], company_uuid = row["company_uuid"], name = row["name"],
        created_at = row["created_at"], created_by = row["created_by"], updated_at = row["updated_at"],
        updated_by = row["updated_by"], deleted_at = row["deleted_at"]
    });
}
