using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>Row locks of the company tables, held until the commit of the write</summary>
public static class Locks
{
    /// <summary>select ... for update of the row (nothing when there is none)</summary>
    public static Task Row(AppDbContext db, string table, Guid id, CancellationToken ct = default) =>
        db.Database.ExecuteSqlRawAsync($"select 1 from {table} where tenant_id = {{0}} and id = {{1}} for update",
            [db.CurrentTenantId, id], ct);
}
