using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static async Task SettleSubscriptionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        string status;
        Guid planId;
        Guid? nextPlanId;
        DateTimeOffset? periodStart, periodEnd;

        {
            var sel = conn.Sql("""
                select status, plan_id, next_plan_id, period_start, period_end
                from subscription
                where company_id = $1
                """, tx);
            await using var r = await sel.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return;
            status = r.GetString(0);
            planId = r.GetGuid(1);
            nextPlanId = r.IsDBNull(2) ? null : r.GetGuid(2);
            periodStart = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            periodEnd = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
        }

        if (status == "canceled")
            return;

        var dirty = false;
        {
            var paidCmd = conn.Sql("""
                select period_start, period_end, plan_id
                from invoice
                where company_id = $1
                  and status = 'paid' and not annual_seat
                  and period_start <= $2
                  and ($3::timestamptz is null or period_end > $3)
                order by period_start asc
                """, tx);
            await using var r = await paidCmd.ExecuteReaderAsync([
                companyId,
                now,
                PgSql.Typed(NpgsqlDbType.TimestampTz, periodEnd)
            ], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                periodStart = r.GetFieldValue<DateTimeOffset>(0);
                periodEnd = r.GetFieldValue<DateTimeOffset>(1);
                planId = r.GetGuid(2);
                if (nextPlanId == planId)
                    nextPlanId = null;
                dirty = true;
            }
        }

        DateTimeOffset? minDue = null;
        {
            var dueCmd = conn.Sql("select min(due_at) from invoice where company_id = $1 and status = 'open' and not annual_seat", tx);
            var val = await dueCmd.ExecuteScalarAsync([companyId], ct);
            if (val is DateTimeOffset dto) minDue = dto;
            else if (val is DateTime dt) minDue = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        var nextStatus = minDue is { } d && now >= d.AddDays(settings.BillingGraceDays) ? "read_only"
            : minDue is { } d2 && now >= d2 ? "past_due"
            : periodEnd.HasValue ? "active"
            : "trialing";

        if (nextStatus != status)
        {
            status = nextStatus;
            dirty = true;
        }

        if (dirty)
        {
            var upd = conn.Sql("""
                update subscription
                set status = $1, plan_id = $2, next_plan_id = $3, period_start = $4, period_end = $5, updated_at = $6
                where company_id = $7
                """, tx);
            await upd.ExecuteAsync([
                status,
                planId,
                PgSql.Typed(NpgsqlDbType.Uuid, nextPlanId),
                periodStart,
                periodEnd,
                now,
                companyId
            ], ct);
        }
    }
}
