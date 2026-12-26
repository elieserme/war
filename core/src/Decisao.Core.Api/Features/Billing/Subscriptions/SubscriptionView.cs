using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    internal static async Task<JsonObject> BuildSubscriptionViewAsync(
        NpgsqlConnection conn,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        SubscriptionRow? sub = null;
        {
            var cmd = conn.Sql("""
                select company_id, plan_id, status, trial_ends_at, period_start, period_end,
                       next_plan_id, last_paid_at, discount_percent, discount_until, created_at, updated_at
                from subscription
                where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                """);
            await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (await r.ReadAsync(ct))
                sub = ReadSubscriptionRow(r);
        }

        if (sub is null)
            throw ProblemException.NotFound("Assinatura");

        var plan = await LoadPlanByIdAsync(conn, null, sub.PlanId, ct) ?? throw ProblemException.NotFound("Plano");
        if (plan.MaxUsers is int included)
        {
            var seats = conn.Sql("""
                select coalesce(sum(a.quantity),0) from seat_addon a join annual_seat_cycle c
                    on (c.tenant_id,c.company_uuid,c.id)=(a.tenant_id,a.company_uuid,a.cycle_id)
                where a.tenant_id=(select tenant_id from public.company where id = $1 and deleted_at is null)
                  and c.starts_on <= $2 and c.ends_on > $2
                    and not exists (
                        select 1 from invoice i where i.tenant_id=a.tenant_id and i.company_uuid=a.company_uuid
                            and i.id=a.invoice_id and i.status in ('refunded','void'))
                    and a.deleted_at is null and c.deleted_at is null
                """);
            var extra = (long)(await seats.ExecuteScalarAsync([companyId, BusinessDate.At(now)], ct))!;
            plan = plan with { MaxUsers = (int)Math.Min(int.MaxValue, included + extra) };
        }
        var nextPlan = sub.NextPlanId.HasValue ? await LoadPlanByIdAsync(conn, null, sub.NextPlanId.Value, ct) : null;
        var (users, stores) = await LoadUsageCountsAsync(conn, null, companyId, now, ct);

        var local = now.ToOffset(SaoPauloOffset);
        var monthStart = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, SaoPauloOffset).ToUniversalTime();
        var fdCmd = conn.Sql("""
            select (select count(*) from fiscal_document where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
              and created_at >= $2)
                 + (select count(*) from fiscal_event where tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                   and created_at >= $2)
            """);
        var fiscalDocs = (long)(await fdCmd.ExecuteScalarAsync([companyId, monthStart], ct) ?? 0L);

        var credit = await LoadCreditBalanceAsync(conn, companyId, ct);

        JsonObject? openInvoiceView = null;
        {
            var openCmd = conn.Sql($"""
                select {InvoiceSelectColumns}
                from invoice
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1 and status = 'open'
                order by due_at asc, number asc
                limit 1
                """);
            InvoiceRow? openInv = null;
            await using (var r = await openCmd.ExecuteReaderAsync([companyId], cancellationToken: ct))
            {
                if (await r.ReadAsync(ct))
                    openInv = ReadInvoiceRow(r);
            }
            if (openInv is not null)
            {
                var openPlanName = await GetPlanNameAsync(conn, openInv.PlanId, ct);
                openInvoiceView = BuildInvoiceView(openInv, openPlanName);
            }
        }

        return new JsonObject
        {
            ["status"] = sub.Status,
            ["readOnly"] = sub.Status == "read_only",
            ["plan"] = BuildPlanView(plan),
            ["nextPlan"] = nextPlan is null ? null : BuildPlanView(nextPlan),
            ["trialEndsAt"] = FormatInstantNullable(sub.TrialEndsAt),
            ["periodStart"] = FormatInstantNullable(sub.PeriodStart),
            ["periodEnd"] = FormatInstantNullable(sub.PeriodEnd),
            ["lastPaidAt"] = FormatInstantNullable(sub.LastPaidAt),
            ["usage"] = new JsonObject
            {
                ["users"] = users,
                ["stores"] = stores,
                ["fiscalDocuments"] = fiscalDocs
            },
            ["discountPercent"] = sub.DiscountPercent.HasValue ? FormatMoney2(sub.DiscountPercent.Value) : null,
            ["discountUntil"] = FormatInstantNullable(sub.DiscountUntil),
            ["credit"] = FormatMoney2(credit),
            ["openInvoice"] = openInvoiceView,
            ["createdAt"] = FormatInstant(sub.CreatedAt)
        };
    }

    private static async Task<decimal> LoadCreditBalanceAsync(
        NpgsqlConnection conn,
        string companyId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var cmd = conn.Sql("select coalesce(sum(amount), 0) from company_credit where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and company_id = $1", tx);
        return Convert.ToDecimal(await cmd.ExecuteScalarAsync([companyId], ct) ?? 0m, CultureInfo.InvariantCulture);
    }
}
