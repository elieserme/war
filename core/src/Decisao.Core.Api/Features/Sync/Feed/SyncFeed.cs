using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Features.ServiceOrders;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sync;

public static class SyncFeed
{
    public const int DefaultLimit = 500;
    public const int MaxLimit = 1000;
    public const int Window = 90;
    public const int MobileWindow = 30;

    /// <summary>Rows newer than this wait for the next call; tests set it to TimeSpan.Zero.</summary>
    public static TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(5);

    private static readonly string[] ScopePermissions = ["products.view_cost", "sales.view_all", "service_orders.view_all"];

    public static readonly IReadOnlyList<SyncEntity> Entities =
    [
        new ResourceSyncEntity("store", RegistersEndpoints.StoreSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0) qb.Push(" and t.id = any(").Bind(s.Stores).Push(")");
        }),
        new ResourceSyncEntity("warehouse", RegistersEndpoints.WarehouseSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0) qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
        }),
        new ResourceSyncEntity("category", RegistersEndpoints.ProductCategorySpec),
        new ResourceSyncEntity("unit", RegistersEndpoints.UnitSpec),
        new ResourceSyncEntity("brand", RegistersEndpoints.BrandSpec),
        new ResourceSyncEntity("payment_method", RegistersEndpoints.PaymentMethodSpec),
        new ResourceSyncEntity("payment_term", RegistersEndpoints.PaymentTermSpec),
        new ResourceSyncEntity("product", ProductsEndpoints.ProductSpec),
        new ResourceSyncEntity("service_order_question", ServiceOrdersEndpoints.QuestionSpec),
        new StockBalanceSyncEntity(),
        new ResourceSyncEntity("partner", PartnersEndpoints.PartnerSpec, (_, qb) => qb.Push(" and t.is_customer")),
        new CashSessionSyncEntity(),
        new ResourceSyncEntity("sales_order", SalesEndpoints.OrderSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            var since = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)).AddDays(-(s.Mobile ? MobileWindow : Window));
            if (s.Mobile || !s.Caller.Can("sales.view_all"))
                qb.Push(" and t.seller_id = ").Bind(s.Caller.UserId);
            qb.Push(" and t.issue_date >= ").Bind(since);
        }),
        new ResourceSyncEntity("service_order", ServiceOrdersEndpoints.OrderSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            var since = DateTimeOffset.UtcNow.AddDays(-(s.Mobile ? MobileWindow : Window));
            if (s.Mobile || !s.Caller.Can("service_orders.view_all"))
                qb.Push(" and (t.technician_id = ").Bind(s.Caller.UserId).Push(" or t.attendant_id = ").Bind(s.Caller.UserId).Push(")");
            qb.Push(" and (t.status not in ('delivered', 'cancelled') or t.opened_at >= ").Bind(since).Push(")");
        }),
    ];

    // Bound lookahead so a full page does not fetch positions for the entire feed.
    internal const int PositionBatchSize = 3;

    internal static async Task<List<SyncPosition>[]> ReadPositionsAsync(
        SyncSessionContext session, SyncEntity[] entities, SyncCursor cursor, DateTime horizon, int take, CancellationToken ct)
    {
        var batch = new PgReadBatch(session.Connection, session.Transaction);
        foreach (var entity in entities)
            batch.Add(entity.BuildPage(session, cursor.Entities.GetValueOrDefault(entity.Name), horizon, take));

        var pages = new List<SyncPosition>[entities.Length];
        await using var reader = await batch.ExecuteReaderAsync(ct);
        for (var i = 0; i < pages.Length; i++)
        {
            if (i > 0 && !await reader.NextResultAsync(ct))
                throw new InvalidOperationException("Missing sync position result.");
            var page = pages[i] = [];
            while (await reader.ReadAsync(ct))
                page.Add(new SyncPosition(reader.GetFieldValue<DateTimeOffset>(0).UtcDateTime, reader.GetGuid(1)));
        }
        return pages;
    }

    public static string ScopeOf(CallerContext caller, IReadOnlyList<Guid> stores, bool mobile, string generation)
    {
        // Changes to the visible catalog invalidate the local mirror even when no row was edited.
        var sb = new StringBuilder(mobile ? "mobile|" : string.Empty);
        sb.Append(caller.TenantId).Append('|').Append(caller.CompanyUuid).Append('|').Append(caller.UserId).Append('|');
        sb.Append(string.Join(",", stores.Select(s => s.ToString()).Order(StringComparer.Ordinal))).Append('|');
        foreach (var e in Entities.Where(e => caller.Can(e.Permission)))
            sb.Append(e.Name).Append(',');
        sb.Append('|');
        foreach (var p in ScopePermissions.Where(caller.Can))
            sb.Append(p).Append(',');
        if (generation.Length > 0) sb.Append('|').Append(generation);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    public static JsonObject MakeChange(string entity, string op, Guid id, JsonNode? data = null)
    {
        var obj = new JsonObject
        {
            ["entity"] = entity,
            ["op"] = op,
            ["id"] = id.ToString()
        };
        if (data is not null)
            obj["data"] = data;
        return obj;
    }
}
