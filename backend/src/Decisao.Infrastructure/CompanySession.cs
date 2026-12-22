using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Infrastructure;

/// <summary>Creates an independent EF unit of work for callers that supply an explicit company and actor.</summary>
public sealed class CompanySession(NpgsqlDataSource source)
{
    /// <summary>Runs one company operation with transaction-local RLS settings and commits only after saving tracked changes.</summary>
    public async Task<T> RunAsync<T>(CompanyScope scope, Func<AppDbContext, CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        if (scope.TenantId == Guid.Empty || scope.CompanyId == Guid.Empty ||
            scope.ActorId == Guid.Empty || scope.CorrelationId == Guid.Empty)
            throw new ArgumentException("Incomplete company scope.", nameof(scope));

        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(source).Options;
        await using var db = new AppDbContext(options, scope);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // The final true limits each setting to this transaction. A pooled connection must not retain a prior tenant.
        await db.Database.ExecuteSqlAsync($"""
            SELECT set_config('app.tenant_id', {scope.TenantId.ToString()}, true),
                   set_config('app.company_id', {scope.CompanyId.ToString()}, true)
            """, ct);
        var result = await action(db, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
