using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public sealed record LotQty(
    string Code,
    decimal Quantity,
    DateOnly? Expiration = null,
    DateOnly? Manufacturing = null);

public static partial class StockService
{
    private const int MaxLots = 500;

    public static List<LotQty> LotsOf(string? json, string path)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch { throw ProblemException.Invalid(path, "Informe uma lista de lotes ou séries."); }
        return LotsOf(parsed, path);
    }

    public static List<LotQty> LotsOf(JsonNode? node, string path)
    {
        if (node is null) return [];
        if (node is not JsonArray arr)
            throw ProblemException.Invalid(path, "Informe uma lista de lotes ou séries.");
        if (arr.Count > MaxLots)
            throw ProblemException.Invalid(path, $"No máximo {MaxLots} lotes ou séries por item.");

        var lots = new List<LotQty>(arr.Count);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < arr.Count; i++)
        {
            var at = $"{path}[{i}]";
            if (arr[i] is not JsonObject obj)
                throw ProblemException.Invalid(at + ".code", "Informe o lote ou o número de série.");

            var code = (obj["code"] as JsonValue)?.TryGetValue<string>(out var rawCode) == true ? rawCode?.Trim() ?? string.Empty : string.Empty;
            if (code.Length == 0)
                throw ProblemException.Invalid(at + ".code", "Informe o lote ou o número de série.");
            if (code.Length > 60)
                throw ProblemException.Invalid(at + ".code", "O lote ou a série tem no máximo 60 caracteres.");

            var quantity = 1m;
            if (obj.TryGetPropertyValue("quantity", out var qNode) && qNode is not null)
            {
                decimal qDec;
                if (qNode is JsonValue qv && qv.TryGetValue<decimal>(out qDec)) { }
                else if (qNode is JsonValue qsv && qsv.TryGetValue<string>(out var qs) &&
                         decimal.TryParse(qs.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out qDec)) { }
                else
                    throw ProblemException.Invalid(at + ".quantity", "A quantidade deve ser maior que zero.");

                if (qDec <= 0m)
                    throw ProblemException.Invalid(at + ".quantity", "A quantidade deve ser maior que zero.");
                quantity = Scale(qDec, 4);
            }

            var exp = ParseLotDate(obj, "expirationDate", at + ".expirationDate");
            var man = ParseLotDate(obj, "manufacturingDate", at + ".manufacturingDate");
            if (exp.HasValue && man.HasValue && exp.Value < man.Value)
                throw ProblemException.Invalid(at + ".expirationDate", "A validade deve ser depois da fabricação.");

            if (index.TryGetValue(code, out var existingIdx))
            {
                var cur = lots[existingIdx];
                lots[existingIdx] = cur with
                {
                    Quantity = Scale(cur.Quantity + quantity, 4),
                    Expiration = cur.Expiration ?? exp,
                    Manufacturing = cur.Manufacturing ?? man
                };
            }
            else
            {
                index[code] = lots.Count;
                lots.Add(new LotQty(code, quantity, exp, man));
            }
        }
        return lots;
    }

    private static DateOnly? ParseLotDate(JsonObject obj, string key, string path)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is not JsonValue jv || !jv.TryGetValue<string>(out var text))
            throw ProblemException.Invalid(path, "Informe uma data (aaaa-mm-dd).");
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        if (!DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid(path, "Informe uma data (aaaa-mm-dd).");
        return d;
    }

    public static string LotsJson(IReadOnlyList<LotQty> lots)
    {
        var arr = new JsonArray();
        foreach (var l in lots)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["code"] = l.Code,
                ["quantity"] = Scale(l.Quantity, 4).ToString("F4", CultureInfo.InvariantCulture),
                ["expirationDate"] = l.Expiration?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["manufacturingDate"] = l.Manufacturing?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
        }
        return arr.ToJsonString();
    }

    public static async Task<Dictionary<Guid, List<LotQty>>> LoadMovementLotsAsync(DbWriteTx tx, Guid[] movementIds, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<LotQty>>();
        if (movementIds.Length == 0) return map;
        var cmd = tx.Sql("""
            select ml.movement_id, l.code, ml.quantity
            from stock_movement_lot ml
            join stock_lot l on l.company_uuid = ml.company_uuid and l.id = ml.lot_id
            where (ml.tenant_id, ml.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and ml.movement_id = any($2)
            order by ml.movement_id, l.code
            """);
        await using var r = await cmd.ExecuteReaderAsync([tx.TenantId, movementIds], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(new LotQty(r.GetString(1), r.GetDecimal(2)));
        }
        return map;
    }
}
