using System.Globalization;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static void MapListAndCount(RouteGroupBuilder group, ResourceSpec spec)
    {
        group.MapGet("", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var paging = PageRequest.Parse(ctx.Request.Query);
            var queryParams = ExtractQueryParams(ctx.Request.Query);
            var filterCols = spec.FilterColumnsFor(caller);

            var where = BuildVisibleQuery(caller, spec, " where tenant_id = ");
            where.ApplyFilters(filterCols, queryParams, spec.SearchSqlColumns(), spec.ExtraFilterParams,
                inlineShortSearch: spec.Table == "product");
            spec.Hooks.Filter(ctx.Request.Query, where, caller);
            var orderBy = SqlQueryBuilder.BuildOrderBy(filterCols, queryParams, "id");

            var whereSql = where.Sql;
            var pageSql = $"select {spec.SelectColumnList} from {spec.Table}{whereSql}{orderBy} offset {paging.Offset} limit {paging.Size}";
            if (spec.Children.Count == 0)
                return new FlatPageResult(ctx, db, caller, spec, paging, where, pageSql);

            var (records, total) = await db.ReadAsync(caller.CompanyId, (conn, token) =>
                ReadChildPageAsync(conn, caller, spec, paging, where, pageSql, token), ct);

            PaginationHeaders.Apply(ctx, paging, total);
            return WriteRecordsResult(caller, records, ctx.RequestServices);
        }).WithSummary($"List {spec.Entity}");

        group.MapGet("/count", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var where = BuildVisibleQuery(caller, spec, $"select count(*) from {spec.Table} where tenant_id = ");

            var total = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                if (spec.RowSecurity)
                    return await DbSession.ReadScopedAsync(conn, caller, where.Sql, where.Parameters,
                        static async (reader, ct) => await reader.ReadAsync(ct) ? reader.GetInt64(0) : 0L, token);
                var cmd = conn.Sql(where.Sql);
                return (long)(await cmd.ExecuteScalarAsync([.. where.Parameters], token))!;
            }, ct);

            return Results.Text(total.ToString(CultureInfo.InvariantCulture), "application/json");
        }).WithSummary($"Count {spec.Entity}");
    }

    private static void MapDetail(RouteGroupBuilder group, ResourceSpec spec, string? detailSql)
    {
        group.MapGet("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            if (detailSql is not null && Guid.TryParse(id, out var key) && !ctx.Items.ContainsKey(CallerContext.HttpItemKey))
                return await ReadAuthorizedDetailAsync(ctx, db, spec, detailSql, key, ct);

            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var uuid = ParsePathGuid(id);

            var record = await ReadForResponseAsync(db, caller, spec, uuid, ct);

            if (record is null || !CanCallerSee(caller, spec, record))
                throw ProblemException.NotFound();

            return WriteRecordResult(caller, record, ctx.RequestServices);
        }).WithSummary($"Get {spec.Entity} by id");
    }
}
