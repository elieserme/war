using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> SetCompanyPartnerAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);
        if (!PlatformShared.TryGetGuid(body, "partnerId", out var partnerId))
            throw ProblemException.Invalid("partnerId", "Parceiro inválido.");

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var sel = conn.Sql("select partner_id from subscription where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null) for update", tx);

            Guid? existingPartnerId;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Assinatura da empresa não encontrada.");
                existingPartnerId = r.IsDBNull(0) ? null : r.GetGuid(0);
            }

            if (partnerId is { } wanted)
            {
                var chk = conn.Sql("select exists (select 1 from platform_partner where id = $1 and status = 'active')", tx);
                if (!(bool)(await chk.ExecuteScalarAsync([wanted], tok) ?? false))
                    throw ProblemException.Invalid("partnerId", "Parceiro não encontrado ou inativo.");
            }

            if (existingPartnerId != partnerId)
            {
                var now = DateTimeOffset.UtcNow;
                var upd = conn.Sql("""
                    update subscription
                    set partner_id = $1, partner_since = $2, updated_at = $3
                    where tenant_id = (select tenant_id from public.company where id = $4 and deleted_at is null)
                    """, tx);
                await upd.ExecuteAsync([
                    PgSql.Typed(NpgsqlDbType.Uuid, partnerId),
                    partnerId.HasValue ? (object)now : DBNull.Value,
                    now,
                    id
                ], tok);

                var data = new JsonObject
                {
                    ["from"] = existingPartnerId?.ToString(),
                    ["to"] = partnerId?.ToString()
                };
                await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.partner", "company", id, data, now, tok);
            }
            return true;
        }, ct);

        return Results.NoContent();
    }
}
