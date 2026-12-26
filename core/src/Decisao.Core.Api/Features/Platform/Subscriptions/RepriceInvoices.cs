using System.Globalization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformBillingLogic
{
    public static async Task RepriceOpenInvoicesAndSettleAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid effectivePlanId;
        decimal planPrice;
        decimal? discountPercent;
        DateTimeOffset? discountUntil;

        {
            var subCmd = conn.Sql("""
                select coalesce(s.next_plan_id, s.plan_id), p.price, s.discount_percent, s.discount_until
                from subscription s
                join plan p on p.id = coalesce(s.next_plan_id, s.plan_id)
                where s.company_id = $1
                """, tx);
            await using var r = await subCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return;
            effectivePlanId = r.GetGuid(0);
            planPrice = r.GetDecimal(1);
            discountPercent = r.IsDBNull(2) ? null : r.GetDecimal(2);
            discountUntil = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
        }

        var openInvoices = new List<(Guid Id, DateTimeOffset PeriodStart, decimal OldTotal)>();
        {
            var oCmd = conn.Sql("""
                select id, period_start, total
                from invoice
                where company_id = $1 and status = 'open' and not annual_seat
                order by period_start asc, number asc
                for update
                """, tx);
            await using var r = await oCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                openInvoices.Add((r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetDecimal(2)));
        }

        foreach (var (invId, periodStart, oldTotal) in openInvoices)
        {
            var discount = 0m;
            if (discountPercent is { } pct && (!discountUntil.HasValue || periodStart < discountUntil.Value))
                discount = PlatformShared.Round2(planPrice * pct / 100m);

            await conn.Sql("delete from company_credit where invoice_id = $1", tx).ExecuteAsync([invId], ct);

            decimal balance;
            {
                var balCmd = conn.Sql("select coalesce(sum(amount), 0) from company_credit where company_id = $1", tx);
                balance = Convert.ToDecimal(await balCmd.ExecuteScalarAsync([companyId], ct) ?? 0m, CultureInfo.InvariantCulture);
            }

            var rest = planPrice - discount;
            var creditApplied = 0m;
            if (balance > 0m)
            {
                creditApplied = Math.Min(balance, rest);
                var insCred = conn.Sql("""
                    insert into company_credit (id, company_id, amount, invoice_id, reason, created_at)
                    values ($1, $2, $3, $4, 'Abatido na fatura', $5)
                    """, tx);
                await insCred.ExecuteAsync([Guid.CreateVersion7(), companyId, -creditApplied, invId, now], ct);
            }

            var nextTotal = rest - creditApplied;
            var clearPending = nextTotal != oldTotal;
            {
                var updInv = conn.Sql($"""
                    update invoice
                    set plan_id = $1, amount = $2, discount = $3, credit_applied = $4, total = $5,
                        {(clearPending ? "pending_payment_id = null, " : "")}updated_at = $6
                    where id = $7
                    """, tx);
                await updInv.ExecuteAsync([effectivePlanId, planPrice, discount, creditApplied, nextTotal, now, invId], ct);
            }

            if (nextTotal == 0m)
                await MarkInvoicePaidAsync(conn, tx, settings, invId, "credit", 0m, null, null, now, ct);
        }

        await SettleSubscriptionAsync(conn, tx, settings, companyId, now, ct);
    }

    public static async Task VoidOpenInvoicesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var openIds = new List<Guid>();
        {
            var cmd = conn.Sql("select id from invoice where company_id = $1 and status = 'open' and not annual_seat for update", tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                openIds.Add(r.GetGuid(0));
        }

        if (openIds.Count == 0)
            return;

        var idArray = openIds.ToArray();
        await conn.Sql("delete from company_credit where invoice_id = any($1)", tx).ExecuteAsync([idArray], ct);

        {
            var upd = conn.Sql("""
                update invoice
                set status = 'void', pending_payment_id = null, updated_at = $1
                where id = any($2)
                """, tx);
            await upd.ExecuteAsync([now, idArray], ct);
        }
    }
}
