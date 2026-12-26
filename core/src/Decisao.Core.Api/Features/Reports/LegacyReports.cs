using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static async Task<Dictionary<string, string?>[]> QueryLegacySalesByPeriodAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        // Legacy URLs enforce the same seller and store visibility as the current sales reports.
        var cmd = conn.Sql("""
            select code, issue_date, coalesce(customer_name, 'Consumidor Final'), subtotal, discount_amount, total
            from active_sales_order
            where tenant_id = $1 and company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and status = 'completed' and issue_date >= $3 and issue_date <= $4
              and ($5 or seller_id = $6)
              and ($7 or store_id = any($8))
            order by issue_date, code
            limit 20000
            """);
        await using var r = await cmd.ExecuteReaderAsync([
            caller.TenantId, caller.CompanyUuid, from, to, caller.Can(SalesViewAllPermission), caller.UserId,
            !caller.HasStoreRestriction, caller.Access.StoreIds
        ], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = r.GetString(0),
                ["issueDate"] = r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["customerName"] = r.GetString(2),
                ["subtotal"] = Money(r.GetDecimal(3)),
                ["discountAmount"] = Money(r.GetDecimal(4)),
                ["total"] = Money(r.GetDecimal(5))
            });
        }
        return [.. rows];
    }

    private static async Task<Dictionary<string, string?>[]> QueryLegacyFinancialInstallmentsAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql("""
            select t.code, t.kind, t.description, i.due_date, i.status, i.amount, i.paid_amount, i.credited_amount
            from active_financial_installment i
            join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = $1 and i.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and i.due_date >= $3 and i.due_date <= $4
            order by i.due_date, t.code
            limit 20000
            """);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, from, to], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["titleCode"] = r.GetString(0),
                ["kind"] = r.GetString(1),
                ["description"] = r.GetString(2),
                ["dueDate"] = r.GetFieldValue<DateOnly>(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["status"] = r.GetString(4),
                ["amount"] = Money(r.GetDecimal(5)),
                ["paidAmount"] = Money(r.GetDecimal(6)),
                ["creditedAmount"] = Money(r.GetDecimal(7))
            });
        }
        return [.. rows];
    }

    private static async Task<Dictionary<string, string?>[]> QueryLegacyDreSummaryAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql("""
            select coalesce(c.dre_group, 'other'), c.name, c.kind, coalesce(sum(t.amount), 0)
            from financial_transaction t
            join active_financial_category c on c.company_uuid = t.company_uuid and c.id = t.category_id
            where t.tenant_id = $1 and t.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and t.reversed_at is null and t.transaction_date >= $3 and t.transaction_date <= $4
            group by c.dre_group, c.name, c.kind
            order by c.kind desc, c.name
            """);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, from, to], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["dreGroup"] = r.GetString(0),
                ["categoryName"] = r.GetString(1),
                ["kind"] = r.GetString(2),
                ["total"] = Money(r.GetDecimal(3))
            });
        }
        return [.. rows];
    }
}
