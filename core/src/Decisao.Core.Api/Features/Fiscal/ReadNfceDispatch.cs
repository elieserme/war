using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record NfceDispatch(Guid DocumentId, string AccessKey, string Status, int Attempts, string? Code,
    string? CancelStatus, bool CanRecheck, DateTimeOffset? NextAttempt, string? Protocol = null,
    string? CancelProtocol = null, string? ServiceCode = null, DateTimeOffset? CheckedAt = null)
{
    public string Authorizer => "SP65";
    public string Model => "65";
    public string IssuerState => "SP";
    public string Environment => "homologation";
    public bool IsReturn => false;
    public JsonElement[] Events => [];
}

internal static class ReadNfceDispatch
{
    internal static async Task<IResult> ReadAsync(Guid storeId, Guid id, HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var job = await db.ReadAsync(caller.CompanyId,
            (conn, token) => FindAsync(conn, null, caller, storeId, id, token), ct);
        return TypedResults.Ok(job ?? throw ProblemException.NotFound());
    }

    internal static async Task<NfceDispatch?> FindAsync(NpgsqlConnection conn, NpgsqlTransaction? transaction,
        CallerContext caller, Guid storeId, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select d.access_key, d.status, d.attempts, d.code, d.cancel_status, d.rechecked, d.next_attempt,
                   d.protocol, d.cancel_protocol, d.service_code, d.checked_at
            from nfce_dispatch d
            join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (d.tenant_id,d.company_uuid,d.store_id)
            join store s on (s.tenant_id,s.company_uuid,s.id) = (d.tenant_id,d.company_uuid,d.store_id)
            join sales_order o on (o.tenant_id,o.company_uuid,o.store_id,o.id) =
                (d.tenant_id,d.company_uuid,d.store_id,d.sale_id)
            join nfce_contingency c on (c.tenant_id,c.company_uuid,c.store_id,c.id,c.sale_id) =
                (d.tenant_id,d.company_uuid,d.store_id,d.document_id,d.sale_id)
            where d.tenant_id = $1 and d.company_uuid = $2 and d.store_id = $3 and d.document_id = $4
              and d.deleted_at is null and i.deleted_at is null and s.deleted_at is null
              and o.deleted_at is null and c.deleted_at is null
            """, conn, transaction);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;

        string? Text(int index) => r.IsDBNull(index) ? null : r.GetString(index);
        DateTimeOffset? Time(int index) => r.IsDBNull(index) ? null : r.GetFieldValue<DateTimeOffset>(index);
        var cancel = Text(4);
        var status = cancel == "cancelled" ? cancel : r.GetString(1);
        var code = Text(3);
        return new(id, r.GetString(0), status, r.GetInt32(2), code, cancel,
            NfceIssues.CanRecheck(status, code, r.GetBoolean(5)),
            status is "pending" or "lookup" ? Time(6) : null, Text(7), Text(8), Text(9), Time(10));
    }
}
