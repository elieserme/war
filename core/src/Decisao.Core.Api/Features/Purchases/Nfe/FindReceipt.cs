using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeExistingReceiptResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("status")] string Status);

public static partial class PurchasesParityEndpoints
{
    // Cancelled receipts release the key, matching the unique index on active receipts.
    private static async Task<NfeExistingReceiptResponse?> FindReceiptAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string companyId, string key, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, code, status
            from active_purchase_receipt
            where (tenant_id, company_uuid) = (
                select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and invoice_key = $2 and status <> 'cancelled'
            limit 1
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([companyId, key], cancellationToken: ct);
        return await r.ReadAsync(ct) ? new NfeExistingReceiptResponse(r.GetGuid(0), r.GetString(1), r.GetString(2)) : null;
    }
}
