using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

internal static class PartnerCommissions
{
    public static async Task EarnAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        string companyId,
        string companyName,
        DateTimeOffset periodStart,
        decimal paid,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (paid <= 0m)
            return;

        Guid partnerId;
        decimal pct;
        int? months;
        DateTimeOffset? since;

        {
            var cmd = conn.Sql("""
                select p.id, p.commission_percent, p.commission_months, s.partner_since
                from subscription s
                join platform_partner p on p.id = s.partner_id
                where (s.tenant_id, s.company_uuid) = (
                    select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and s.company_id = $1 and p.status = 'active'
                limit 1
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return;
            partnerId = r.GetGuid(0);
            pct = r.GetDecimal(1);
            months = r.IsDBNull(2) ? null : r.GetInt32(2);
            since = r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3);
        }

        var within = !months.HasValue || (since.HasValue && periodStart < since.Value.AddMonths(months.Value));
        var amount = Round2(paid * pct / 100m);
        if (!within || amount <= 0m)
            return;

        // Only positive entries are unique per invoice. Partial refunds may add several negative entries.
        var ins = conn.Sql("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            on conflict (invoice_id) where amount > 0 do nothing
            """, tx);
        await ins.ExecuteAsync([
            Guid.CreateVersion7(),
            partnerId,
            companyId,
            companyName,
            invoiceId,
            Round2(paid),
            pct,
            amount,
            now
        ], ct);
    }

    public static async Task ReverseAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid invoiceId,
        string companyId,
        decimal refunded,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid partnerId;
        decimal pct;
        string companyName;
        decimal remaining;

        {
            var cmd = conn.Sql("""
                select partner_id, percent, company_name,
                       (select sum(amount) from partner_commission where invoice_id = $1)
                from partner_commission
                where invoice_id = $1 and company_id = $2 and amount > 0
                limit 1
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([invoiceId, companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return;
            partnerId = r.GetGuid(0);
            pct = r.GetDecimal(1);
            companyName = r.GetString(2);
            remaining = r.GetDecimal(3);
        }

        // Use the original partner and rate even after reassignment. Paid commissions offset the next payout.
        var takeBack = Math.Min(Round2(refunded * pct / 100m), remaining);
        if (takeBack <= 0m)
            return;

        var ins = conn.Sql("""
            insert into partner_commission (id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """, tx);
        await ins.ExecuteAsync([
            Guid.CreateVersion7(),
            partnerId,
            companyId,
            companyName,
            invoiceId,
            -Round2(refunded),
            pct,
            -takeBack,
            now
        ], ct);
    }

    private static decimal Round2(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
