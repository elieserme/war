using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static string BuildAuthorizedDetailSql(ResourceSpec spec)
    {
        if (spec.Children.Count != 0 || spec.StoreJsonField is not null)
            throw new InvalidOperationException($"Unsupported access scope for {spec.Entity}.");

        // Keep the access row for denied or missing records so 401/403 take precedence over 404.
        var fields = string.Join(", ", spec.Fields.Select(f => $"d.{f.SqlColumn}"));
        return $"""
            with access_row(active, read_only, tenant_id, user_id, session_active, company_uuid, stores, roles, permissions) as materialized (
                {MembershipReader.AccessSql}
            )
            select a.active, a.read_only, a.tenant_id, a.user_id, a.session_active, a.company_uuid,
                   a.stores, a.roles, a.permissions, d.id, {fields}
            from access_row a
            left join {spec.Table} d on d.tenant_id = a.tenant_id and d.company_uuid = a.company_uuid
                and d.id = $5 and d.deleted_at is null
                and a.active and a.session_active and a.user_id = $6
                and ('owner' = any(a.roles) or $7 = any(a.permissions))
            """;
    }

    private static Task<IResult> ReadAuthorizedDetailAsync(HttpContext context, DbSession db, ResourceSpec spec,
        string sql, Guid id, CancellationToken ct)
    {
        var claims = AuthHelpers.ValidateClaims(context);
        var permission = spec.ActionPermission("read");
        var graceDays = context.RequestServices.GetRequiredService<AppSettings>().BillingGraceDays;
        return db.ReadAsync(claims.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            MembershipReader.BindAccess(cmd, claims.MembershipId!.Value, claims.CompanyId, claims.SessionId, graceDays);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(claims.UserId);
            cmd.Parameters.AddWithValue(permission);

            var record = new CrudRecord(spec);
            CallerContext caller;
            await using (var reader = await cmd.ExecuteReaderAsync(token))
            {
                var access = await MembershipReader.ReadAccessAsync(reader, token);
                caller = AuthHelpers.BindCaller(context, claims, access);
                caller.Require(permission);
                const int detailOffset = 9;
                if (reader.IsDBNull(detailOffset)) throw ProblemException.NotFound();
                ReadInto(reader, record, detailOffset);
            }

            await spec.Hooks.PreloadAsync(conn, null, caller, [record], token);
            if (!CanCallerSee(caller, spec, record)) throw ProblemException.NotFound();
            return WriteRecordResult(caller, record, context.RequestServices);
        }, ct);
    }
}
