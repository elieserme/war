using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static async Task<JsonObject?> LoadSubscriptionViewAsync(
        NpgsqlConnection conn,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid planId;
        Guid? nextPlanId;
        string status;
        DateTimeOffset? trialEndsAt, periodStart, periodEnd, lastPaidAt, discountUntil;
        decimal? discountPercent;
        DateTimeOffset createdAt;

        {
            var cmd = conn.Sql("""
                select plan_id, next_plan_id, status, trial_ends_at, period_start, period_end,
                       last_paid_at, discount_percent, discount_until, created_at
                from subscription
                where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                """);
            await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return null;
            planId = r.GetGuid(0);
            nextPlanId = r.IsDBNull(1) ? null : r.GetGuid(1);
            status = r.GetString(2);
            trialEndsAt = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
            periodStart = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
            periodEnd = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5);
            lastPaidAt = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6);
            discountPercent = r.IsDBNull(7) ? null : r.GetDecimal(7);
            discountUntil = r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8);
            createdAt = r.GetFieldValue<DateTimeOffset>(9);
        }

        var planObj = await LoadPlanJsonAsync(conn, planId, ct);
        var nextPlanObj = nextPlanId.HasValue ? await LoadPlanJsonAsync(conn, nextPlanId.Value, ct) : null;

        long usersCount, storesCount, fiscalCount;
        decimal credit;
        var monthStart = PlatformShared.SaoPauloMonthStart(PlatformShared.SaoPauloLocal(now).Year, PlatformShared.SaoPauloLocal(now).Month);
        {
            var uCmd = conn.Sql("""
                select
                    public.core_used_seats(public.core_tenant($1), $2),
                    (select count(*) from active_store where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                      and deleted_at is null),
                    (select count(*) from fiscal_document where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                      and created_at >= $3)
                    + (select count(*) from fiscal_event where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                      and created_at >= $3),
                    (select coalesce(sum(amount), 0) from company_credit where company_id = $1)
                """);
            await using var r = await uCmd.ExecuteReaderAsync([companyId, now, monthStart], cancellationToken: ct);
            await r.ReadAsync(ct);
            usersCount = r.GetInt64(0);
            storesCount = r.GetInt64(1);
            fiscalCount = r.GetInt64(2);
            credit = r.GetDecimal(3);
        }

        JsonObject? openInvoice = null;
        {
            var oCmd = conn.Sql("""
                select i.id, i.number, i.company_id, i.company_name, i.plan_id, coalesce(p.name, ''),
                       i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
                       i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
                       i.mp_payment_id, i.note, i.created_at
                from invoice i
                left join plan p on p.id = i.plan_id
                where i.company_id = $1 and i.status = 'open' and not i.annual_seat
                order by i.due_at asc, i.number asc
                limit 1
                """);
            await using var r = await oCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (await r.ReadAsync(ct))
                openInvoice = ReadInvoiceView(r);
        }

        return new JsonObject
        {
            ["status"] = status,
            ["readOnly"] = status == "read_only",
            ["plan"] = planObj,
            ["nextPlan"] = nextPlanObj,
            ["trialEndsAt"] = PlatformShared.FormatInstant(trialEndsAt),
            ["periodStart"] = PlatformShared.FormatInstant(periodStart),
            ["periodEnd"] = PlatformShared.FormatInstant(periodEnd),
            ["lastPaidAt"] = PlatformShared.FormatInstant(lastPaidAt),
            ["usage"] = new JsonObject
            {
                ["users"] = usersCount,
                ["stores"] = storesCount,
                ["fiscalDocuments"] = fiscalCount
            },
            ["discountPercent"] = PlatformShared.FormatMoney(discountPercent),
            ["discountUntil"] = PlatformShared.FormatInstant(discountUntil),
            ["credit"] = PlatformShared.FormatMoney(credit),
            ["openInvoice"] = openInvoice,
            ["createdAt"] = PlatformShared.FormatInstant(createdAt)
        };
    }

    private static async Task<JsonObject?> LoadPlanJsonAsync(NpgsqlConnection conn, Guid planId, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, code, name, description, price, max_users, max_stores, max_fiscal_documents,
                   active, public, is_default, sort_order
            from plan
            where id = $1
            """);
        await using var r = await cmd.ExecuteReaderAsync([planId], cancellationToken: ct);
        if (!await r.ReadAsync(ct))
            return null;

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["code"] = r.GetString(1),
            ["name"] = r.GetString(2),
            ["description"] = r.IsDBNull(3) ? null : r.GetString(3),
            ["price"] = PlatformShared.FormatMoney(r.GetDecimal(4)),
            ["maxUsers"] = r.IsDBNull(5) ? (int?)null : r.GetInt32(5),
            ["maxStores"] = r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
            ["maxFiscalDocuments"] = r.IsDBNull(7) ? (int?)null : r.GetInt32(7),
            ["active"] = r.GetBoolean(8),
            ["public"] = r.GetBoolean(9),
            ["isDefault"] = r.GetBoolean(10),
            ["sortOrder"] = r.GetInt32(11)
        };
    }
}
