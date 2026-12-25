using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static readonly bool Shared = Environment.GetEnvironmentVariable("TRIAL_SHARED") == "1";

    private static async Task<IResult> DirectAsync(HttpContext ctx, DbSession session, ResourceSpec spec,
        string? id, CancellationToken ct)
    {
        var permission = spec.ActionPermission("read");
        if (!Shared || ctx.Items.ContainsKey(CallerContext.HttpItemKey))
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, permission, ct);
            return await session.ReadAsync(caller.CompanyId, (conn, token) => Read(conn, caller, token), ct);
        }
        var claims = AuthHelpers.ValidateClaims(ctx);
        return await session.ReadAsync(claims.CompanyId, async (conn, token) =>
        {
            var access = await MembershipReader.ReadAccessAsync(conn, claims.CompanyId, claims.MembershipId!.Value,
                token, sessionId: claims.SessionId, graceDays: ctx.RequestServices.GetRequiredService<AppSettings>().BillingGraceDays);
            var caller = AuthHelpers.BindCaller(ctx, claims, access);
            caller.Require(permission);
            return await Read(conn, caller, token);
        }, ct);

        async Task<IResult> Read(NpgsqlConnection conn, CallerContext caller, CancellationToken token)
        {
            await using var db = CatalogContext.Open(conn, caller.TenantId, caller.CompanyUuid);
            await using var transaction = Environment.GetEnvironmentVariable("JIT_FORCE_RLS") == "1"
                ? await db.Database.BeginTransactionAsync(token) : null;
            if (transaction != null)
                await db.Database.ExecuteSqlAsync(
                    $"select set_config('core.tenant_id',{caller.TenantId}::uuid::text,true),set_config('core.company_uuid',{caller.CompanyUuid}::uuid::text,true)", token);
            IResult result = spec.Table == "product"
                ? await ProductResult(db, ctx, caller, spec, id, token)
                : await CategoryResult(db, ctx, caller, spec, id, token);
            if (transaction != null) await transaction.CommitAsync(token);
            return result;
        }
    }

    private sealed class DirectJson(Action<Utf8JsonWriter> write) : CrudJsonResult
    {
        protected override Task WriteAsync(Utf8JsonWriter writer)
        {
            write(writer);
            return Task.CompletedTask;
        }
    }

    // Generated projections
}
