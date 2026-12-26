using System.Buffers;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    private static async Task<string> BuildLotsJsonIfTrackedAsync(
        DbWriteTx tx,
        ParsedNfeDet det,
        Guid productId,
        decimal expectedQty,
        CancellationToken ct)
    {
        if (det.Lots.Count == 0) return "[]";

        var cmd = tx.Sql("select tracking from active_product where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
        if (await cmd.ExecuteScalarAsync([tx.TenantId, productId], ct) as string != "lot") return "[]";

        var parsed = new List<(string Code, decimal Qty, string? Mfg, string? Exp)>(det.Lots.Count);
        var sum = 0m;
        foreach (var l in det.Lots)
        {
            var q = Round(ParseAmount(l.Quantity), 4);
            var code = LimitRunes(l.Number, 60);
            if (code.Length == 0 || q <= 0m) return "[]";
            sum += q;
            parsed.Add((code, q, ExtractDate(l.Manufacturing), ExtractDate(l.Expiration)));
        }

        if (Round(sum, 4) != Round(expectedQty, 4)) return "[]";

        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartArray();
            foreach (var (code, q, mfg, exp) in parsed)
            {
                w.WriteStartObject();
                w.WriteString("code", code);
                w.WriteNumber("quantity", q);
                if (mfg is not null) w.WriteString("manufacturingDate", mfg);
                if (exp is not null) w.WriteString("expirationDate", exp);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }
}
