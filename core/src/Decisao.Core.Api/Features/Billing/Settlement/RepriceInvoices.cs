using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task<bool> RepriceOpenInvoicesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        AppSettings settings,
        SubscriptionRow sub,
        PlanRow effectivePlan,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var openInvoices = new List<InvoiceRow>();
        {
            var cmd = conn.Sql($"""
                select {InvoiceSelectColumns}
                from invoice
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1 and status = 'open' and not annual_seat
                order by due_at asc, number asc
                for update
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([sub.CompanyId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                openInvoices.Add(ReadInvoiceRow(r));
        }

        var statusChanged = false;
        foreach (var inv in openInvoices)
        {
            var amount = effectivePlan.Price;
            var discount = 0m;
            if (sub.DiscountPercent is { } pct && (sub.DiscountUntil is null || inv.PeriodStart < sub.DiscountUntil.Value))
                discount = Round2(amount * pct / 100m);

            await conn.Sql("delete from company_credit where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and invoice_id = $1", tx).ExecuteAsync([inv.Id, inv.CompanyId], ct);

            var balance = await LoadCreditBalanceAsync(conn, sub.CompanyId, ct, tx);
            var rest = Math.Max(amount - discount, 0m);
            var credit = 0m;
            if (balance > 0 && rest > 0)
            {
                credit = Math.Min(balance, rest);
                var insCred = conn.Sql("""
                    insert into company_credit (id, company_id, amount, invoice_id, reason, created_at)
                    values ($1, $2, $3, $4, 'Abatido na fatura', $5)
                    """, tx);
                await insCred.ExecuteAsync([Guid.CreateVersion7(), sub.CompanyId, -credit, inv.Id, now], ct);
            }

            var total = Math.Max(rest - credit, 0m);
            var pendingId = inv.Total != total ? null : inv.PendingPaymentId;

            {
                var updInv = conn.Sql("""
                    update invoice
                    set plan_id = $1, amount = $2, discount = $3, credit_applied = $4,
                        total = $5, pending_payment_id = $6, updated_at = $7
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $9 and deleted_at is null)
                      and id = $8
                    """, tx);
                await updInv.ExecuteAsync([
                    effectivePlan.Id,
                    amount,
                    discount,
                    credit,
                    total,
                    pendingId,
                    now,
                    inv.Id,
                    inv.CompanyId
                ], ct);
            }

            if (total == 0m)
            {
                var repriced = inv with
                {
                    PlanId = effectivePlan.Id,
                    Amount = amount,
                    Discount = discount,
                    CreditApplied = credit,
                    Total = 0m,
                    PendingPaymentId = null
                };
                await MarkInvoicePaidAsync(conn, tx, settings, repriced, "credit", 0m, null, null, now, ct);
                if (await SettleSubscriptionAsync(conn, tx, settings, sub, now, ct))
                    statusChanged = true;
            }
        }

        return statusChanged;
    }
}
