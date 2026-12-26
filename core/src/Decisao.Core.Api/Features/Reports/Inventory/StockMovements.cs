using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static readonly string[] StockSourceTables = ["sales_order", "purchase_receipt", "service_order", "stock_transfer", "inventory_count"];

    private static ReportCatalogEntry DefineStockMovements() =>
        new("stock-movements", "Movimentação de estoque (kardex)", "Saldo inicial, movimentos e saldo final.", "reports.stock", "landscape",
        [
            new("group", "Produto · depósito", "text"),
            new("occurredAt", "Data", "datetime"),
            new("reason", "Motivo", "text"),
            new("document", "Documento", "text"),
            new("notes", "Observação", "text"),
            new("in", "Entrada", "quantity"),
            new("out", "Saída", "quantity"),
            new("balance", "Saldo", "quantity"),
            new("averageCost", "Custo médio", "money")
        ], SupportedFormats,
        [
            new("productId", "Produto", "uuid"),
            new("warehouseId", "Depósito", "uuid"),
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("reason", "Motivo", "enum")
        ], "movimentacao-de-estoque") { RequiresCatalogScope = true };

    private static async Task<(ReportColumnDef[], Dictionary<string, string?>[])> QueryStockMovementsAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var productId = ParseGuid(query["productId"].FirstOrDefault(), "productId");
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var reason = query["reason"].FirstOrDefault()?.Trim();
        var showCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,
                   m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at,
                   p.sku, p.name, w.name
            from stock_movement m
            join active_product p on p.company_uuid = m.company_uuid and p.id = m.product_id
            join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
            where m.tenant_id =
            """).BindTenant(caller, "m.")
              .Push(" and m.occurred_at >= ").Bind(startTs)
              .Push(" and m.occurred_at < ").Bind(endTs);

        if (productId.HasValue) qb.Push(" and m.product_id = ").Bind(productId.Value);
        if (warehouseId.HasValue) qb.Push(" and m.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (!string.IsNullOrEmpty(reason)) qb.Push(" and m.reason = ").Bind(reason);
        qb.Push(" order by p.name, w.name, m.occurred_at, m.id limit 20000");

        var moves = new List<(Guid Pid, Guid Wid, string Dir, string Reason, decimal Qty, decimal BalAfter, decimal CostAfter, string? SrcType, Guid? SrcId, string? Notes, DateTimeOffset At, string Sku, string PName, string WName)>();
        await using (var r = await conn.Sql(qb.Sql).ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                moves.Add((
                    r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
                    r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6),
                    r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetGuid(8),
                    r.IsDBNull(9) ? null : r.GetString(9), r.GetFieldValue<DateTimeOffset>(10),
                    r.GetString(11), r.GetString(12), r.GetString(13)));
            }
        }

        // Resolve source document codes
        var docCodes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tbl in StockSourceTables)
        {
            var ids = moves.Where(m => m.SrcType == tbl && m.SrcId.HasValue).Select(m => m.SrcId!.Value).Distinct().ToArray();
            if (ids.Length == 0) continue;
            var cmd = conn.Sql($"select id, code from {tbl} where deleted_at is null and tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = any($3)");
            await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, ids], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                docCodes[$"{tbl}/{r.GetGuid(0)}"] = r.GetString(1);
        }

        // Opening balances before period start
        var obQb = new SqlQueryBuilder("""
            select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after
            from stock_movement
            where tenant_id =
            """).BindTenant(caller).Push(" and occurred_at < ").Bind(startTs);
        if (productId.HasValue) obQb.Push(" and product_id = ").Bind(productId.Value);
        if (warehouseId.HasValue) obQb.Push(" and warehouse_id = ").Bind(warehouseId.Value);
        obQb.Push(" order by product_id, warehouse_id, occurred_at desc, id desc");

        var opening = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await using (var r = await conn.Sql(obQb.Sql).ExecuteReaderAsync([.. obQb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
                opening[$"{r.GetGuid(0)}/{r.GetGuid(1)}"] = r.GetDecimal(2);
        }

        var rows = new List<Dictionary<string, string?>>();
        string? currentGroup = null;
        string? lastBal = null;

        void AppendClosing()
        {
            if (currentGroup is null || lastBal is null) return;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = currentGroup,
                ["reason"] = "Saldo final",
                ["balance"] = lastBal
            });
        }

        foreach (var m in moves)
        {
            var key = $"{m.Pid}/{m.Wid}";
            var group = $"{m.Sku} — {m.PName} · {m.WName}";
            if (currentGroup != group)
            {
                AppendClosing();
                currentGroup = group;
                var openBal = opening.GetValueOrDefault(key, 0m);
                rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["group"] = group,
                    ["reason"] = "Saldo inicial",
                    ["balance"] = Qty(openBal)
                });
            }

            var isIn = m.Dir == "in";
            var balStr = Qty(m.BalAfter);
            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = group,
                ["occurredAt"] = m.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["reason"] = TranslateStockReason(m.Reason),
                ["document"] = m.SrcType is not null && m.SrcId.HasValue ? docCodes.GetValueOrDefault($"{m.SrcType}/{m.SrcId}") : null,
                ["notes"] = m.Notes,
                ["in"] = isIn ? Qty(m.Qty) : null,
                ["out"] = isIn ? null : Qty(m.Qty),
                ["balance"] = balStr
            };
            if (showCost) row["averageCost"] = m.CostAfter.ToString("F4", CultureInfo.InvariantCulture);
            rows.Add(row);
            lastBal = balStr;
        }
        AppendClosing();

        var cols = showCost ? allColumns : allColumns.Where(c => c.Key != "averageCost").ToArray();
        return (cols, [.. rows]);
    }
}
