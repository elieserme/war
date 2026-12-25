using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;
using System.Data.Common;
using System.Diagnostics;

namespace Decisao.Core.Api.Infrastructure.Data;

internal static class Probe
{
    private const string Columns = "select sku from product where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null";
    private const string Scope = "select set_config('core.tenant_id',$1::uuid::text,true),set_config('core.company_uuid',$2::uuid::text,true)";
    internal static void Map(WebApplication app)
    {
        app.MapGet("/bench/static", () => Ok()).ExcludeFromDescription();
        app.MapGet("/bench/jwt", (HttpContext ctx) =>
        {
            AuthHelpers.ValidateClaims(ctx);
            return Ok();
        }).ExcludeFromDescription();
        app.MapGet("/bench/access", async (HttpContext ctx, CancellationToken ct) =>
        {
            await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
            return Ok();
        }).ExcludeFromDescription();
        app.MapGet("/bench/{mode}/{id:guid}", Read).ExcludeFromDescription();
    }

    private static IResult Ok() => Results.Text("{\"ok\":true}", "application/json");

    private static async Task<IResult> Read(HttpContext ctx, DbSession db, string mode, Guid id, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
        var spec = ProductsEndpoints.ProductSpec;
        var sql = mode == "full" ? $"select {spec.SelectColumnList} from product where tenant_id=$1 and company_uuid=$2 and id=$3 and deleted_at is null" : Columns;
        var args = new object?[] { caller.TenantId, caller.CompanyUuid, id };
        return await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            if (mode == "raw")
            {
                await using var batch = new NpgsqlBatch(conn);
                var scope = new NpgsqlBatchCommand(Scope);
                scope.Parameters.AddWithValue(caller.TenantId);
                scope.Parameters.AddWithValue(caller.CompanyUuid);
                batch.BatchCommands.Add(scope);
                var query = new NpgsqlBatchCommand(sql);
                foreach (var arg in args) query.Parameters.AddWithValue(arg!);
                batch.BatchCommands.Add(query);
                await using var reader = await batch.ExecuteReaderAsync(token);
                await reader.NextResultAsync(token);
                return await Render(reader, token);
            }
            return await DbSession.ReadScopedAsync(conn, caller, sql, args, Render, token);
        }, ct);

        async Task<IResult> Render(DbDataReader reader, CancellationToken token)
        {
            if (!await reader.ReadAsync(token)) throw ProblemException.NotFound();
            if (mode != "full") return Results.Text(reader.GetString(0), "text/plain");
            var row = new CrudRecord(spec);
            GenericCrudEngine.ReadInto(reader, row);
            return GenericCrudEngine.WriteRecordResult(caller, row, ctx.RequestServices);
        }
    }

    internal sealed class Steps
    {
        private long last = Stopwatch.GetTimestamp();
        private readonly List<long> times = [];
        internal void Mark()
        {
            var now = Stopwatch.GetTimestamp();
            times.Add((now - last) * 1000000 / Stopwatch.Frequency);
            last = now;
        }
        internal void Finish(HttpContext ctx)
        {
            Mark();
            ctx.Response.Headers["X-Steps"] = string.Join(",", times);
        }
    }
}
