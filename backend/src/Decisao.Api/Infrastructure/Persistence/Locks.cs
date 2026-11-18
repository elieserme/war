using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>Row locks of the company tables, held until the commit of the write</summary>
public static class Locks
{
    /// <summary>select ... for update of the row (nothing when there is none)</summary>
    public static Task Row(AppDbContext db, string table, Guid id, CancellationToken ct = default)
    {
        // The table is a name of the code, never of a request: only a company table is taken
        if (!TenantTables.Names.Contains(table))
        {
            throw new ArgumentException($"not a company table: {table}", nameof(table));
        }
#pragma warning disable EF1002 // the table is checked above; the values are parameters
        return db.Database.ExecuteSqlRawAsync($"select 1 from {table} where tenant_id = {{0}} and id = {{1}} for update",
            [db.CurrentTenantId, id], ct);
#pragma warning restore EF1002
    }
}
