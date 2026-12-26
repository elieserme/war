using System.Data.Common;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private sealed record SubscriptionRow(
        string CompanyId,
        Guid PlanId,
        string Status,
        DateTimeOffset? TrialEndsAt,
        DateTimeOffset? PeriodStart,
        DateTimeOffset? PeriodEnd,
        Guid? NextPlanId,
        DateTimeOffset? LastPaidAt,
        decimal? DiscountPercent,
        DateTimeOffset? DiscountUntil,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt);

    private static async Task<SubscriptionRow?> LoadSubscriptionLockedAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select company_id, plan_id, status, trial_ends_at, period_start, period_end,
                   next_plan_id, last_paid_at, discount_percent, discount_until, created_at, updated_at
            from subscription
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and company_id = $1
            for update
            """, tx);
        await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
        return await r.ReadAsync(ct) ? ReadSubscriptionRow(r) : null;
    }

    private static SubscriptionRow ReadSubscriptionRow(DbDataReader r) => new(
        CompanyId: r.GetString(0),
        PlanId: r.GetGuid(1),
        Status: r.GetString(2),
        TrialEndsAt: r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3),
        PeriodStart: r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
        PeriodEnd: r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        NextPlanId: r.IsDBNull(6) ? null : r.GetGuid(6),
        LastPaidAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
        DiscountPercent: r.IsDBNull(8) ? null : r.GetDecimal(8),
        DiscountUntil: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(10),
        UpdatedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11));
}
