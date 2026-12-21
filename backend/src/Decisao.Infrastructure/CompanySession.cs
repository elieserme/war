using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Infrastructure;

public sealed class CompanySession(NpgsqlDataSource source)
{
    public async Task<T> RunAsync<T>(CompanyScope scope, Func<AppDbContext, CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        if (scope.TenantId == Guid.Empty || scope.CompanyId == Guid.Empty ||
            scope.ActorId == Guid.Empty || scope.CorrelationId == Guid.Empty)
            throw new ArgumentException("Incomplete company scope.", nameof(scope));

        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(source).Options;
        await using var db = new AppDbContext(options, scope);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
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
