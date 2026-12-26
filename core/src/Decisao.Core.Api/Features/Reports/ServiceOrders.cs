using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static readonly string[] ServiceOrderStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed", "delivered", "cancelled"];

    private static ReportCatalogEntry DefineServiceOrders() =>
        new("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento.", "reports.sales", "portrait",
        [
            new("status", "Situação", "text"),
            new("count", "Quantidade", "integer", Total: true),
            new("total", "Valor", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("technicianId", "Técnico", "uuid")
        ], "ordens-de-servico");

    private static async Task<Dictionary<string, string?>[]> QueryServiceOrdersAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var techId = caller.Can(ServiceOrdersViewAllPermission)
            ? ParseGuid(query["technicianId"].FirstOrDefault(), "technicianId")
            : caller.UserId;

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select o.status, count(*), coalesce(sum(o.total), 0)
            from active_service_order o
            where o.tenant_id =
            """).BindTenant(caller, "o.")
              .Push(" and o.opened_at >= ").Bind(startTs)
              .Push(" and o.opened_at < ").Bind(endTs);

        if (techId.HasValue) qb.Push(" and o.technician_id = ").Bind(techId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push(" group by o.status");

        var byStatus = new Dictionary<string, (long Count, decimal Total)>(StringComparer.Ordinal);
        await using (var r = await conn.Sql(qb.Sql).ExecuteReaderAsync([.. qb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
                byStatus[r.GetString(0)] = (r.GetInt64(1), r.GetDecimal(2));
        }

        var rows = new List<Dictionary<string, string?>>();
        foreach (var st in ServiceOrderStatuses)
        {
            if (!byStatus.TryGetValue(st, out var val) || val.Count == 0) continue;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["status"] = TranslateServiceOrderStatus(st),
                ["count"] = val.Count.ToString(CultureInfo.InvariantCulture),
                ["total"] = Money(val.Total)
            });
        }
        return [.. rows];
    }
}
