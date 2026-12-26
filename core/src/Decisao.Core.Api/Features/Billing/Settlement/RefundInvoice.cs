using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static async Task RecordRefundAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        InvoiceRow inv,
        decimal amount,
        string reason,
        string? mpRefundId,
        Guid? accountId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        {
            var ins = conn.Sql("""
                insert into invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
                values ($1, $2, $3, $4, $5, $6, $7)
                """, tx);
            await ins.ExecuteAsync([
                Guid.CreateVersion7(),
                inv.Id,
                amount,
                reason,
                mpRefundId,
                accountId.HasValue ? (object)accountId.Value : DBNull.Value,
                now
            ], ct);
        }

        await PartnerCommissions.ReverseAsync(conn, tx, inv.Id, inv.CompanyId, amount, now, ct);

        var newRefunded = inv.Refunded + amount;
        var paid = inv.PaidAmount ?? inv.Total;
        var newStatus = newRefunded < paid ? "paid" : "refunded";

        var upd = conn.Sql("""
            update invoice
            set refunded = $1, status = $2, updated_at = $3
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $5 and deleted_at is null)
              and id = $4
            """, tx);
        await upd.ExecuteAsync([newRefunded, newStatus, now, inv.Id, inv.CompanyId], ct);
    }

    private static decimal RefundableAmount(InvoiceRow inv) =>
        inv.Status != "paid" ? 0m : Math.Max((inv.PaidAmount ?? inv.Total) - inv.Refunded, 0m);
}
