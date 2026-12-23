using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    // Lock the same rows as settlement posting. Reduce principal in due-date order,
    // keeping cash, interest, discounts and every original installment amount intact.
    internal static async Task CreditPurchaseAsync(DbWriteTx tx, CrudRecord receipt, decimal amount, CancellationToken ct)
    {
        var receiptId = receipt.Id!.Value;
        var lines = new List<(Guid Title, Guid Id, decimal Open)>();
        await using (var select = tx.CreateCommand("""
            select t.id, i.id, i.amount - i.paid_amount - i.credited_amount
            from active_financial_installment i
            join active_financial_title t on t.tenant_id = i.tenant_id and t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1)
                and t.source_type = 'purchase_receipt' and t.source_id = $2 and t.kind = 'payable'
                and t.status <> 'cancelled' and i.status <> 'cancelled'
            order by i.due_date, i.installment_number, i.id for update of i, t
            """))
        {
            select.Parameters.AddWithValue(tx.TenantId);
            select.Parameters.AddWithValue(receiptId);
            await using var reader = await select.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                lines.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetDecimal(2)));
        }
        if (lines.Count == 0 || lines.Any(i => i.Title != lines[0].Title || i.Open < 0))
            throw ProblemException.Conflict("invalid_payable", "Confira o título da compra antes de devolver.");
        var titleId = lines[0].Title;
        var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, true, ct)
            ?? throw ProblemException.NotFound();
        foreach (var line in lines)
        {
            var credit = Math.Min(amount, line.Open);
            if (credit == 0) continue;
            await using var update = tx.CreateCommand("""
                update active_financial_installment
                set credited_amount = credited_amount + $1,
                    status = case when paid_amount + credited_amount + $1 < amount then 'partial'
                                  when paid_amount > 0 then 'paid' else 'credited' end,
                    updated_at = $2, updated_by = $3
                where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
                """);
            update.Parameters.AddWithValue(credit);
            update.Parameters.AddWithValue(tx.Now);
            update.Parameters.AddWithValue(tx.ActorId);
            update.Parameters.AddWithValue(tx.TenantId);
            update.Parameters.AddWithValue(line.Id);
            await update.ExecuteNonQueryAsync(ct);
            amount -= credit;
        }
        await RefreshTitleStatusAsync(tx, titleId, ct);
        await AuditTouchedTitlesAsync(tx, new() { [titleId] = before }, ct);

        // Only the paid excess becomes a supplier receivable. The receipt is the
        // source of every such title, so an operator can trace multiple refunds.
        if (amount == 0) return;
        // A reimbursed purchase reduces its original expense category, never sales revenue.
        var category = before.GetGuid("categoryId")!.Value;
        var today = BusinessDate.Today;
        var refundId = await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
            "receivable", receipt.GetGuid("supplierId"), $"Devolução de compra {receipt.GetString("code")}",
            category, null, today, amount, "purchase_return", receiptId, null, [(today, amount, null)]), ct);
        var refund = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, refundId, false, ct)
            ?? throw ProblemException.NotFound();
        await tx.AuditAsync("FinancialTitle", refundId, AuditRevType.Create, GenericCrudEngine.BuildSnapshotJson(refund), ct);
    }
}
