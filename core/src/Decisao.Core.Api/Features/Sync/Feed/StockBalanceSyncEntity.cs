using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sync;

public sealed class StockBalanceSyncEntity() : SyncEntity("stock_balance", "stock.read")
{
    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, "stock_balance", qb =>
        {
            if (s.Stores.Length > 0)
            {
                qb.Push(" and exists (select 1 from active_warehouse w where w.company_uuid = t.company_uuid and w.id = t.warehouse_id and w.store_id = any(")
                  .Bind(s.Stores).Push("))");
            }
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var canCost = s.Caller.Can(ProductsEndpoints.ViewCostPermission);
        var cmd = s.Connection.Sql("""
            select b.id, b.product_id, b.warehouse_id, w.store_id, b.quantity, b.reserved_quantity, b.average_cost, b.last_movement_at
            from stock_balance b
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            where b.tenant_id = $1 and b.company_uuid = $2 and b.id = any($3)
            """, s.Transaction);

        var dict = new Dictionary<Guid, JsonNode?>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetGuid(0);
            var qty = r.GetDecimal(4);
            var res = r.GetDecimal(5);
            dict[id] = new JsonObject
            {
                ["id"] = id.ToString(),
                ["productId"] = r.GetGuid(1).ToString(),
                ["warehouseId"] = r.GetGuid(2).ToString(),
                ["storeId"] = r.GetGuid(3).ToString(),
                ["quantity"] = Math.Round(qty, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["reserved"] = Math.Round(res, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["available"] = Math.Round(qty - res, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["averageCost"] = canCost ? Math.Round(r.GetDecimal(6), 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture) : null,
                ["lastMovementAt"] = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            };
        }
        return dict;
    }
}
