using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public sealed record BoardColumnResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("orders")] JsonArray Orders);

public static partial class ServiceOrdersEndpoints
{
    private static readonly string[] BoardStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

    private static readonly string[] DoneStatuses =
        ["completed", "delivered", "cancelled"];

    private static bool IsOverdue(DateTimeOffset? promisedAt, string? status) =>
        promisedAt.HasValue && promisedAt.Value < DateTimeOffset.UtcNow && !DoneStatuses.Contains(status ?? string.Empty, StringComparer.Ordinal);

    private static async Task<IResult> GetBoardAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "service_orders.read", ct);

        var columns = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            void ApplyScope(SqlQueryBuilder qb)
            {
                qb.Push(" and o.status = any(").Bind(BoardStatuses).Push(")");
                if (!caller.Can(ViewAllPermission))
                    qb.Push(" and (o.technician_id = ").Bind(caller.UserId).Push(" or o.attendant_id = ").Bind(caller.UserId).Push(")");
                if (caller.HasStoreRestriction)
                    qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            }

            var countsQ = new SqlQueryBuilder("select o.status, count(*) from active_service_order o where o.tenant_id = ").BindTenant(caller, "o.");
            ApplyScope(countsQ);
            countsQ.Push(" group by o.status");

            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            await using (var r = await conn.Sql(countsQ.Sql).ExecuteReaderAsync([.. countsQ.Parameters], cancellationToken: token))
            {
                while (await r.ReadAsync(token))
                    counts[r.GetString(0)] = r.GetInt64(1);
            }

            var cardsQ = new SqlQueryBuilder("""
                select id, code, priority, customer_id, customer_name, technician_id, promised_at, status, total from (
                    select o.id, o.code, o.priority, o.customer_id, p.name as customer_name,
                           o.technician_id, o.promised_at, o.status, o.total, o.number,
                           row_number() over (partition by o.status order by o.promised_at is null, o.promised_at, o.number) as position
                    from active_service_order o
                    left join active_partner p on p.company_uuid = o.company_uuid and p.id = o.customer_id
                    where o.tenant_id =
                """).BindTenant(caller, "o.");
            ApplyScope(cardsQ);
            cardsQ.Push(") ranked where position <= 50 order by promised_at is null, promised_at, number");

            var byStatus = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
            foreach (var st in BoardStatuses) byStatus[st] = [];

            await using (var r = await conn.Sql(cardsQ.Sql).ExecuteReaderAsync([.. cardsQ.Parameters], cancellationToken: token))
            {
                while (await r.ReadAsync(token))
                {
                    var st = r.GetString(7);
                    var promised = r.IsDBNull(6) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(6);
                    var card = new JsonObject
                    {
                        ["id"] = r.GetGuid(0).ToString(),
                        ["code"] = r.GetString(1),
                        ["priority"] = r.GetString(2),
                        ["customerId"] = r.GetGuid(3).ToString(),
                        ["customerName"] = r.IsDBNull(4) ? null : r.GetString(4),
                        ["technicianId"] = r.IsDBNull(5) ? null : r.GetGuid(5).ToString(),
                        ["promisedAt"] = promised?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ["overdue"] = IsOverdue(promised, st),
                        ["total"] = FinanceLedgerService.Scale2(r.GetDecimal(8)).ToString("F2", CultureInfo.InvariantCulture)
                    };
                    if (byStatus.TryGetValue(st, out var arr))
                        arr.Add((JsonNode)card);
                }
            }

            return BoardStatuses.Select(st => new BoardColumnResponse(st, counts.GetValueOrDefault(st), byStatus[st])).ToArray();
        }, ct);

        return Results.Ok(columns);
    }
}
