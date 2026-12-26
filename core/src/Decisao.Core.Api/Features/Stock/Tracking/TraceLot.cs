using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> TraceLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var (items, _) = await QueryLotsAsync(
            db, caller, null, null, null, string.Empty, string.Empty, string.Empty, false, null, [id], null, ct);
        if (items.Count == 0) throw ProblemException.NotFound();
        var lot = items[0]!.DeepClone();

        var events = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select m.id, m.occurred_at, m.direction, m.reason, ml.quantity, m.warehouse_id, w.code, w.name,
                       w.store_id, s.name, m.source_type, m.source_id, m.reversal_of, m.notes, m.created_by,
                       coalesce(pr.code, so.code, os.code, st.code, ic.code),
                       case when pr.id is not null then 'supplier' when so.id is not null or os.id is not null then 'customer' end,
                       coalesce(pr.supplier_id, so.customer_id, os.customer_id),
                       coalesce(sp.name, cs.name, so.customer_name, oc.name),
                       coalesce(sp.document, cs.document, so.customer_document, oc.document)
                from stock_movement_lot ml
                join stock_movement m on m.company_uuid = ml.company_uuid and m.id = ml.movement_id
                join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
                join active_store s on s.company_uuid = w.company_uuid and s.id = w.store_id
                left join active_purchase_receipt pr on m.source_type = 'purchase_receipt' and pr.company_uuid = m.company_uuid and pr.id = m.source_id
                left join active_partner sp on sp.company_uuid = pr.company_uuid and sp.id = pr.supplier_id
                left join active_sales_order so on m.source_type = 'sales_order' and so.company_uuid = m.company_uuid and so.id = m.source_id
                left join active_partner cs on cs.company_uuid = so.company_uuid and cs.id = so.customer_id
                left join active_service_order os on m.source_type = 'service_order' and os.company_uuid = m.company_uuid and os.id = m.source_id
                left join active_partner oc on oc.company_uuid = os.company_uuid and oc.id = os.customer_id
                left join active_stock_transfer st on m.source_type = 'stock_transfer' and st.company_uuid = m.company_uuid and st.id = m.source_id
                left join active_inventory_count ic on m.source_type = 'inventory_count' and ic.company_uuid = m.company_uuid and ic.id = m.source_id
                where (ml.tenant_id, ml.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and ml.lot_id = $2
                order by m.occurred_at, m.id
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, id], cancellationToken: token);
            while (await r.ReadAsync(token))
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["movementId"] = r.GetGuid(0).ToString(),
                    ["occurredAt"] = r.GetFieldValue<DateTimeOffset>(1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                    ["direction"] = r.GetString(2),
                    ["reason"] = r.GetString(3),
                    ["quantity"] = FormatScale(r.GetDecimal(4), 4),
                    ["warehouseId"] = r.GetGuid(5).ToString(),
                    ["warehouseCode"] = r.GetString(6),
                    ["warehouseName"] = r.GetString(7),
                    ["storeId"] = r.GetGuid(8).ToString(),
                    ["storeName"] = r.GetString(9),
                    ["sourceType"] = r.IsDBNull(10) ? null : r.GetString(10),
                    ["sourceId"] = r.IsDBNull(11) ? null : r.GetGuid(11).ToString(),
                    ["documentCode"] = r.IsDBNull(15) ? null : r.GetString(15),
                    ["partnerRole"] = r.IsDBNull(16) ? null : r.GetString(16),
                    ["partnerId"] = r.IsDBNull(17) ? null : r.GetGuid(17).ToString(),
                    ["partnerName"] = r.IsDBNull(18) ? null : r.GetString(18),
                    ["partnerDocument"] = r.IsDBNull(19) ? null : r.GetString(19),
                    ["reversalOf"] = r.IsDBNull(12) ? null : r.GetGuid(12).ToString(),
                    ["notes"] = r.IsDBNull(13) ? null : r.GetString(13),
                    ["createdBy"] = r.IsDBNull(14) ? null : r.GetGuid(14).ToString(),
                });
            }
            return arr;
        }, ct);

        return Results.Json(new JsonObject { ["lot"] = lot, ["events"] = events }, AppJsonContext.Default.JsonObject);
    }
}
