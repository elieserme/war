using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineCommissions() =>
        new("commissions", "Comissões", "Comissões de vendedores e técnicos no período.", "reports.sales", "portrait",
        [
            new("person", "Nome", "text"),
            new("role", "Função", "text"),
            new("documents", "Documentos", "integer", Total: true),
            new("base", "Base", "money", Total: true),
            new("percent", "% médio", "percent"),
            new("commission", "Comissão", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("userId", "Vendedor ou técnico", "uuid")
        ], "comissoes");

    private static async Task<Dictionary<string, string?>[]> QueryCommissionsAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var reqUser = ParseGuid(query["userId"].FirstOrDefault(), "userId");
        var sellerFilter = caller.Can(SalesViewAllPermission) ? reqUser : caller.UserId;
        var techFilter = caller.Can(ServiceOrdersViewAllPermission) ? reqUser : caller.UserId;

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var memberPercents = new Dictionary<Guid, decimal>();
        var userNames = new Dictionary<Guid, string>();
        {
            var mCmd = conn.Sql("""
                select m.user_id, m.commission_percent, u.name
                from membership m
                join custom_user u on u.id = m.user_id
                where m.tenant_id = $1 and m.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                """);
            await using var r = await mCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var uid = r.GetGuid(0);
                memberPercents[uid] = r.GetDecimal(1);
                userNames[uid] = r.GetString(2);
            }
        }

        var earned = new Dictionary<string, (string Person, string Role, HashSet<Guid> Docs, decimal Base, decimal Comm)>(StringComparer.Ordinal);
        void Accumulate(string role, Guid userId, Guid docId, decimal amount, decimal pct)
        {
            var key = $"{role}/{userId}";
            if (!earned.TryGetValue(key, out var e))
                e = (userNames.GetValueOrDefault(userId, userId.ToString()), role, [], 0m, 0m);
            e.Docs.Add(docId);
            var comm = Math.Round(amount * pct / 100m, 6, MidpointRounding.AwayFromZero);
            earned[key] = (e.Person, e.Role, e.Docs, e.Base + amount, e.Comm + comm);
        }

        // Seller commissions from completed sales
        var sQb = new SqlQueryBuilder("""
            select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent
            from active_sales_order o
            join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
            where o.tenant_id =
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'completed' and o.seller_id is not null and o.completed_at >= ").Bind(startTs)
              .Push(" and o.completed_at < ").Bind(endTs);
        if (sellerFilter.HasValue) sQb.Push(" and o.seller_id = ").Bind(sellerFilter.Value);
        if (caller.HasStoreRestriction) sQb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");

        await using (var r = await conn.Sql(sQb.Sql).ExecuteReaderAsync([.. sQb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                var seller = r.GetGuid(0);
                var docId = r.GetGuid(1);
                var baseAmt = r.GetDecimal(2);
                var itemPct = r.GetDecimal(3);
                var pct = itemPct > 0m ? itemPct : memberPercents.GetValueOrDefault(seller);
                Accumulate("Vendedor", seller, docId, baseAmt, pct);
            }
        }

        // Technician commissions from delivered service orders
        var tQb = new SqlQueryBuilder("""
            select coalesce(i.technician_id, o.technician_id), o.id, i.total
            from active_service_order o
            join active_service_order_item i on i.company_uuid = o.company_uuid and i.service_order_id = o.id
            where o.tenant_id =
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null")
              .Push(" and o.delivered_at >= ").Bind(startTs)
              .Push(" and o.delivered_at < ").Bind(endTs);
        if (techFilter.HasValue) tQb.Push(" and coalesce(i.technician_id, o.technician_id) = ").Bind(techFilter.Value);
        if (caller.HasStoreRestriction) tQb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");

        await using (var r = await conn.Sql(tQb.Sql).ExecuteReaderAsync([.. tQb.Parameters], cancellationToken: ct))
        {
            while (await r.ReadAsync(ct))
            {
                var tech = r.GetGuid(0);
                var docId = r.GetGuid(1);
                var baseAmt = r.GetDecimal(2);
                Accumulate("Técnico", tech, docId, baseAmt, memberPercents.GetValueOrDefault(tech));
            }
        }

        return earned.Values
            .OrderBy(e => e.Person, StringComparer.Ordinal)
            .ThenBy(e => e.Role, StringComparer.Ordinal)
            .Select(e =>
            {
                var comm = FinanceLedgerService.Scale2(e.Comm);
                return new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["person"] = e.Person,
                    ["role"] = e.Role,
                    ["documents"] = e.Docs.Count.ToString(CultureInfo.InvariantCulture),
                    ["base"] = Money(e.Base),
                    ["percent"] = e.Base != 0m ? Percent(comm, e.Base) : null,
                    ["commission"] = Money(comm)
                };
            })
            .ToArray();
    }
}
