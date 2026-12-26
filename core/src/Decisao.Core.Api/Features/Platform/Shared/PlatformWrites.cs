using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformShared
{
    public static async Task WriteAuditAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PlatformCaller? caller,
        string action,
        string targetType,
        string targetId,
        JsonObject? data,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var cmd = conn.Sql("""
            insert into platform_audit (id, account_id, action, target_type, target_id, data, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, tx);
        await cmd.ExecuteAsync([
            Guid.CreateVersion7(),
            PgSql.Typed(NpgsqlDbType.Uuid, caller?.AccountId),
            action,
            string.IsNullOrEmpty(targetType) ? DBNull.Value : targetType,
            string.IsNullOrEmpty(targetId) ? DBNull.Value : targetId,
            PgSql.Typed(NpgsqlDbType.Jsonb, (data ?? new JsonObject()).ToJsonString()),
            caller?.Ip,
            now
        ], ct);
    }

    public static async Task EnqueueMailAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string? companyId,
        string toEmail,
        string template,
        JsonObject payload,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(toEmail))
            return;

        var cmd = conn.Sql("""
            insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, $2, $3, $4, $5, 'pending', 0, $6, $6)
            """, tx);
        await cmd.ExecuteAsync([
            Guid.CreateVersion7(),
            string.IsNullOrEmpty(companyId) ? DBNull.Value : companyId,
            toEmail,
            template,
            PgSql.Typed(NpgsqlDbType.Jsonb, payload.ToJsonString()),
            now
        ], ct);
    }

    public static async Task EndAccountSessionsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid accountId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await conn.Sql("update platform_session set revoked_at = $1 where account_id = $2 and revoked_at is null", tx).ExecuteAsync([now, accountId], ct);
    }
}
