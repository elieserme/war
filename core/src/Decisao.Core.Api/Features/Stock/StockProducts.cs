using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public sealed record ProductStockInfo(
    Guid Id,
    string Sku,
    string Kind,
    bool ControlsStock,
    decimal CostPrice,
    string Tracking)
{
    public bool IsStocked => ControlsStock && Kind != "service";
    public bool IsTracked => Tracking is "lot" or "serial";
}

public static partial class StockService
{
    public static async Task<bool> IsNegativeStockAllowedAsync(DbWriteTx tx, CancellationToken ct)
    {
        var cmd = tx.Sql("select settings from public.company where id = $1");
        var raw = await cmd.ExecuteScalarAsync([tx.TenantId], ct) as string;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("allowNegativeStock", out var prop) && prop.ValueKind == JsonValueKind.True)
                return true;
        }
        catch
        {
            // ignore malformed settings JSON
        }
        return false;
    }

    public static async Task<Dictionary<Guid, ProductStockInfo>> LoadProductsAsync(DbWriteTx tx, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var unique = ids.Distinct().ToArray();
        var map = new Dictionary<Guid, ProductStockInfo>(unique.Length);
        if (unique.Length == 0) return map;

        var cmd = tx.Sql("""
            select id, sku, kind, controls_stock, cost_price, tracking
            from active_product
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and id = any($2)
            """);

        await using var r = await cmd.ExecuteReaderAsync([tx.TenantId, unique], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var info = new ProductStockInfo(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetBoolean(3),
                r.GetDecimal(4),
                r.GetString(5));
            map[info.Id] = info;
        }
        return map;
    }

    public static async Task RequireWarehouseAsync(DbWriteTx tx, Guid? warehouseId, string field, CancellationToken ct)
    {
        if (warehouseId is null)
            throw ProblemException.Invalid(field, "Depósito não encontrado.");

        var cmd = tx.Sql("select active from active_warehouse where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
        var result = await cmd.ExecuteScalarAsync([tx.TenantId, warehouseId.Value], ct);
        if (result is not bool active)
            throw ProblemException.Invalid(field, "Depósito não encontrado.");
        if (!active)
            throw ProblemException.Invalid(field, "O depósito está inativo.");
    }
}
