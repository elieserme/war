using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class SyncService(CommercialContext context,
    SalesService salesService,
    WorkOrderService workOrderService) : CommercialService(context)
{
    private static readonly Dictionary<string, string> ReadPermissions = new()
    {
        ["service_order_question"] = "service_order_questions", ["service_order"] = "service_orders",
        ["payment_method"] = "payment_methods", ["payment_term"] = "payment_terms",
        ["warehouse"] = "warehouses", ["stock_balance"] = "stock",
        ["unit"] = "units", ["brand"] = "brands", ["color"] = "colors",
        ["category"] = "categories", ["partner"] = "partners", ["size"] = "products",
        ["product"] = "products", ["variant"] = "products", ["package"] = "products",
        ["barcode"] = "products", ["price_list"] = "products", ["price"] = "products"
    };

    /// <summary>Reads the next visible synchronization changes from the supplied cursor.</summary>
    internal async Task<IResult> Changes()
    {
        Require("products.read");
        if (Filter("deviceId") is Guid deviceId && await Devices().SingleOrDefaultAsync(x => x.Id == deviceId, Ct) is { } device)
        {
            if (device.UserId != db.Scope.ActorId) throw Problem(409, "device_conflict");
            if (device.RevokedAt != null) throw Problem(401, "device_revoked");
        }
        var profile = Query("profile") ?? "desktop";
        if (profile is not ("desktop" or "mobile")) throw Invalid("profile");
        if (!int.TryParse(Query("limit") ?? "500", out var limit) || limit is < 1 or > 1000) throw Invalid("limit");
        var entities = ReadPermissions.Where(pair => can(pair.Value + ".read")).Select(x => x.Key).ToList();
        if (can("sales.read")) entities.Add("sales_order");
        if (can("cash_sessions.open") || can("cash_sessions.read_all")) entities.Add("cash_session");
        entities.Sort(StringComparer.Ordinal);
        var allowed = await stores.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(Ct);
        // Bind the cursor to the current visibility rules. A client with different grants needs a new mirror.
        var scopeText = $"catalog-v3|{can("service_orders.view_all")}|{can("sales.view_all")}|{can("cash_sessions.read_all")}|{Tenant}|{Company}|{db.Scope.ActorId}|{profile}|{Costs}|{string.Join(',', entities)}|{string.Join(',', allowed)}";
        var scope = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scopeText)));
        var protector = protection.CreateProtector("decisao.catalog.cursor.v1", scope);
        var since = Query("since");
        long start = 0;
        if (!string.IsNullOrEmpty(since))
        {
            try
            {
                if (since.Length > 1024 || !long.TryParse(protector.Unprotect(since), CultureInfo.InvariantCulture, out start))
                    throw Problem(410, "sync_reset");
            }
            catch (CryptographicException) { throw Problem(410, "sync_reset"); }
        }

        var jobs = workOrderService.Jobs();
        var orders = salesService.Sales();
        var sessions = Registers();
        var rows = await db.Set<CatalogChange>().AsNoTracking()
            .Where(x => x.TenantId == Tenant && x.CompanyId == Company && x.Position > start &&
                entities.Contains(x.Entity) && (x.StoreId == null || allowed.Contains(x.StoreId.Value)))
            .Where(x => x.Entity != "sales_order" || orders.Any(d => d.Id == x.RecordId))
            .Where(x => x.Entity != "cash_session" || sessions.Any(d => d.Id == x.RecordId))
            .Where(x => !db.Set<CatalogChange>().Any(newer => newer.TenantId == x.TenantId &&
                newer.CompanyId == x.CompanyId && newer.Entity == x.Entity &&
                newer.RecordId == x.RecordId && newer.Position > x.Position))
            .OrderBy(x => x.Position).Take(limit + 1).ToListAsync(Ct);
        var more = rows.Count > limit;
        if (more) rows.RemoveAt(limit);
        async Task<Dictionary<Guid, T>> LoadChanges<T>(string entity, IQueryable<T> query) where T : FinanceRow
        {
            var ids = rows.Where(x => x.Entity == entity).Select(x => x.RecordId).ToArray();
            if (ids.Length == 0) return [];
            return await query.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, Ct);
        }

        var jobRows = await LoadChanges("service_order", jobs);
        var saleRows = await LoadChanges("sales_order", orders);
        var shiftRows = await LoadChanges("cash_session", sessions);
        var changes = new List<object>();
        foreach (var row in rows)
        {
            if (row.Entity == "service_order")
            {
                if (jobRows.TryGetValue(row.RecordId, out var job))
                    changes.Add(new { entity = row.Entity, op = "upsert", id = row.RecordId, data = workOrderService.WorkView(job) });
                else if (start > 0)
                    changes.Add(new { entity = row.Entity, op = "delete", id = row.RecordId });
            }
            else if (row.Entity == "sales_order")
                changes.Add(new { entity = row.Entity, op = "upsert", id = row.RecordId, data = salesService.SaleView(saleRows[row.RecordId]) });
            else if (row.Entity == "cash_session")
                changes.Add(new { entity = row.Entity, op = "upsert", id = row.RecordId, data = SalesService.RegisterView(shiftRows[row.RecordId]) });
            else if (row.Payload == null) changes.Add(new { entity = row.Entity, op = "delete", id = row.RecordId });
            else
            {
                var data = JsonNode.Parse(row.Payload)!.AsObject();
                if (!Costs && row.Entity == "product") CatalogWire.HideCost(data);
                if (Costs && row.Entity == "product") data["averageCost"] = null;
                if (!Costs && row.Entity == "stock_balance") data["averageCost"] = null;
                changes.Add(new { entity = row.Entity, op = "upsert", id = row.RecordId, data });
            }
        }
        // Advance past examined rows even when projection hides them, or a filtered page may repeat indefinitely.
        var end = rows.Count == 0 ? start : rows[^1].Position;
        // Product costs in the offline mirror are supplied per variation and store by stock_balance.
        var cursor = end == start && !string.IsNullOrEmpty(since) ? since :
            protector.Protect(end.ToString(CultureInfo.InvariantCulture));
        return Results.Ok(new { cursor, more, scope, changes });
    }
}
