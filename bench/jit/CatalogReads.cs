using System.Linq.Expressions;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal sealed partial class CatalogContext
{
    internal sealed record Projection(Guid Id, object?[] Values);
    private static readonly bool Forced = Environment.GetEnvironmentVariable("JIT_FORCE_RLS") == "1";

    internal static async Task<(List<CrudRecord> Rows, long Total)> ReadAsync(NpgsqlConnection conn,
        CallerContext caller, ResourceSpec spec, PageRequest? page, Guid? id, CancellationToken ct)
    {
        if (caller.TenantId == Guid.Empty || caller.CompanyUuid == Guid.Empty || caller.UserId == Guid.Empty)
            throw ProblemException.Forbidden("membership_inactive", "Vínculo inválido.");
        await using var db = CatalogContext.Open(conn, caller.TenantId, caller.CompanyUuid);
        await using var transaction = Forced ? await db.Database.BeginTransactionAsync(ct) : null;
        if (Forced)
            await db.Database.ExecuteSqlAsync(
                $"select set_config('core.tenant_id',{db.Tenant}::uuid::text,true),set_config('core.company_uuid',{db.Company}::uuid::text,true)", ct);
        var (rows, total) = await (spec.Table switch
        {
            "unit" => db.QueryAsync(spec, page, id, UnitRow.Select, UnitRow.Detail, ct),
            "brand" => db.QueryAsync(spec, page, id, BrandRow.Select, BrandRow.Detail, ct),
            "product_category" => db.QueryAsync(spec, page, id, CategoryRow.Select, CategoryRow.Detail, ct),
            "product" => db.QueryAsync(spec, page, id, ProductRow.Select, ProductRow.Detail, ct),
            _ => throw new InvalidOperationException()
        });
        if (spec.Table == "brand" && rows.Count > 0)
        {
            var parents = rows.ToDictionary(r => r.Id!.Value);
            var ids = parents.Keys.ToArray();
            var models = await db.Set<ModelRow>().AsNoTracking().Where(m => ids.Contains(m.brand_id))
                .OrderBy(m => m.position).ThenBy(m => m.id)
                .Select(m => new { m.id, m.brand_id, m.name }).ToListAsync(ct);
            foreach (var model in models)
            {
                var child = new ChildRow(1) { Id = model.id };
                child.Values[0] = model.name;
                parents[model.brand_id].Children[0].Add(child);
            }
        }
        if (transaction != null) await transaction.CommitAsync(ct);
        return (rows, total);
    }

    private async Task<(List<CrudRecord>, long)> QueryAsync<T>(ResourceSpec spec, PageRequest? page, Guid? id,
        Expression<Func<T, Projection>> select, Func<CatalogContext, Guid, IAsyncEnumerable<Projection>> detail, CancellationToken ct) where T : CatalogRow
    {
        var query = Set<T>().AsNoTracking();
        List<Projection> projections;
        long total = 0;
        if (page is PageRequest paging)
        {
            total = await query.LongCountAsync(ct);
            query = query.OrderBy(x => x.id).Skip(checked((int)paging.Offset)).Take((int)paging.Size);
            projections = await query.Select(select).ToListAsync(ct);
        }
        else
        {
            projections = await detail(this, id!.Value).ToListAsync(ct);
        }
        var records = new List<CrudRecord>(projections.Count);
        foreach (var value in projections)
        {
            var row = new CrudRecord(spec) { Id = value.Id };
            value.Values.CopyTo(row.Values, 0);
            records.Add(row);
        }
        return (records, total);
    }
}
