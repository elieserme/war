using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record NfceIssue(Guid DocumentId, Guid SaleId, string AccessKey, string Status, string? Code,
    int Attempts, string? CancelStatus, string? CancelCode, int CancelAttempts, bool CanRecheck);
public sealed record NfceIssuePage(NfceIssue[] Items, Guid? Next);

internal static class NfceIssues
{
    private const int PageSize = 100;

    internal static bool CanRecheck(string status, string? code, bool rechecked) =>
        status == "review" && !rechecked && code is "217" or "204" or "539" or "103" or "105" or "999" or "exchange_failed";

    internal static async Task<IResult> ReadAsync(Guid storeId, string? after, HttpContext ctx,
        DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        Guid cursor = default;
        if (after is not null && (after.Length != 36 || !Guid.TryParseExact(after, "D", out cursor)))
            throw new ProblemException(422, "invalid_cursor", "Cursor inválido", "Informe o UUID do último documento.");

        var page = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select j.document_id, j.sale_id, j.access_key, j.status, j.code, j.attempts,
                       j.cancel_status, j.cancel_code, j.cancel_attempts, j.rechecked
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join lateral (
                    select d.document_id, d.sale_id, d.access_key, d.status, d.code, d.attempts,
                           d.cancel_status, d.cancel_code, d.cancel_attempts, d.rechecked
                    from nfce_dispatch d
                    join sales_order o on (o.tenant_id,o.company_uuid,o.store_id,o.id) =
                        (d.tenant_id,d.company_uuid,d.store_id,d.sale_id)
                    where d.tenant_id = $1 and d.company_uuid = $2 and d.store_id = $3
                      and o.deleted_at is null and d.deleted_at is null and ($4 is null or d.document_id > $4)
                      and (d.status in ('lookup','review','rejected') or d.cancel_status <> 'cancelled')
                    order by d.document_id limit $5
                ) j on true
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                  and i.deleted_at is null and s.deleted_at is null
                order by j.document_id
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, after is null ? DBNull.Value : cursor);
            cmd.Parameters.AddWithValue(PageSize + 1);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            var items = new List<NfceIssue>();
            do
            {
                if (r.IsDBNull(0)) break;
                if (items.Count == PageSize) return new NfceIssuePage([.. items], items[^1].DocumentId);
                var status = r.GetString(3);
                var code = r.IsDBNull(4) ? null : r.GetString(4);
                items.Add(new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), status, code, r.GetInt32(5),
                    r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                    r.GetInt32(8), CanRecheck(status, code, r.GetBoolean(9))));
            } while (await r.ReadAsync(token));
            return new NfceIssuePage([.. items], null);
        }, ct);
        return TypedResults.Ok(page);
    }
}
