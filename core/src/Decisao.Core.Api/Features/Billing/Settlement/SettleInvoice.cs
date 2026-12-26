using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task MarkInvoicePaidAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        InvoiceRow inv,
        string method,
        decimal amount,
        string? mpPaymentId,
        string? note,
        DateTimeOffset now,
        CancellationToken ct)
    {
        {
            var updInv = conn.Sql("""
                update invoice
                set status = 'paid',
                    paid_at = $1,
                    payment_method = $2,
                    paid_amount = $3,
                    mp_payment_id = coalesce($4, mp_payment_id),
                    note = coalesce($5, note),
                    pending_payment_id = null,
                    updated_at = $1
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $7 and deleted_at is null)
                  and id = $6
                """, tx);
            await updInv.ExecuteAsync([
                now,
                method,
                amount,
                mpPaymentId,
                note,
                inv.Id,
                inv.CompanyId
            ], ct);
        }

        if (amount > 0m)
        {
            var updSub = conn.Sql("""
                update subscription
                set last_paid_at = $1, updated_at = $1
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null)
                  and company_id = $2
                """, tx);
            await updSub.ExecuteAsync([now, inv.CompanyId], ct);
        }

        await PartnerCommissions.EarnAsync(conn, tx, inv.Id, inv.CompanyId, inv.CompanyName, inv.PeriodStart, amount, now, ct);
        await EnqueueInvoiceNotificationAsync(conn, tx, settings, inv, amount, now, ct);
    }

    private static async Task<bool> SettleSubscriptionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        SubscriptionRow sub,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (sub.Status == "canceled")
            return false;

        var periodStart = sub.PeriodStart;
        var periodEnd = sub.PeriodEnd;
        var planId = sub.PlanId;
        var nextPlanId = sub.NextPlanId;

        var months = new List<(DateTimeOffset Start, DateTimeOffset End, Guid PlanId)>();
        {
            var mCmd = conn.Sql("""
                select period_start, period_end, plan_id
                from invoice
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1
                  and status = 'paid' and not annual_seat
                  and period_start <= $2
                  and ($3::timestamptz is null or period_end > $3::timestamptz)
                order by period_start asc
                """, tx);
            await using var r = await mCmd.ExecuteReaderAsync([
                sub.CompanyId,
                now,
                PgSql.Typed(NpgsqlDbType.TimestampTz, periodEnd)
            ], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                months.Add((
                    r.GetFieldValue<DateTimeOffset>(0),
                    r.GetFieldValue<DateTimeOffset>(1),
                    r.GetGuid(2)));
            }
        }

        foreach (var m in months)
        {
            periodStart = m.Start;
            periodEnd = m.End;
            planId = m.PlanId;
            if (nextPlanId == m.PlanId)
                nextPlanId = null;
        }

        DateTimeOffset? minDue = null;
        {
            var dueCmd = conn.Sql("""
                select min(due_at)
                from invoice
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1 and status = 'open' and not annual_seat
                """, tx);
            var obj = await dueCmd.ExecuteScalarAsync([sub.CompanyId], ct);
            if (obj is DateTimeOffset dto) minDue = dto;
            else if (obj is DateTime dt) minDue = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        var graceDays = settings.BillingGraceDays;
        var newStatus = minDue is { } d && now >= d.AddDays(graceDays) ? "read_only"
            : minDue is { } d2 && now >= d2 ? "past_due"
            : periodEnd.HasValue ? "active"
            : "trialing";

        var statusChanged = !string.Equals(newStatus, sub.Status, StringComparison.Ordinal);
        if (statusChanged || months.Count > 0)
        {
            var updCmd = conn.Sql("""
                update subscription
                set status = $1, period_start = $2, period_end = $3, plan_id = $4, next_plan_id = $5, updated_at = $6
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $7 and deleted_at is null)
                  and company_id = $7
                """, tx);
            await updCmd.ExecuteAsync([
                newStatus,
                periodStart.HasValue ? (object)periodStart.Value : DBNull.Value,
                periodEnd.HasValue ? (object)periodEnd.Value : DBNull.Value,
                planId,
                nextPlanId.HasValue ? (object)nextPlanId.Value : DBNull.Value,
                now,
                sub.CompanyId
            ], ct);
        }

        return statusChanged;
    }
}
