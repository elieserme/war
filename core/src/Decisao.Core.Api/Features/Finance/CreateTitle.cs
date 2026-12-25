using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Finance;

public sealed record TitleCreateRequest(
    string Kind, // "receivable" | "payable"
    Guid? PartnerId,
    string Description,
    Guid CategoryId,
    Guid? StoreId,
    DateOnly IssueDate,
    decimal TotalAmount,
    string SourceType,
    Guid SourceId,
    string? DocumentNumber,
    (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] Installments);

public static partial class FinanceLedgerService
{
    private sealed record ImmediatePayment(ITenantContext Caller, DateOnly PaidAt, decimal Fee, Guid InstallmentId);

    public static Task<Guid> CreateTitleAsync(DbWriteTx tx, TitleCreateRequest req, CancellationToken ct) =>
        InsertTitleAsync(tx, req, null, ct);

    public static async Task<Guid> CreatePaidTitleAsync(DbWriteTx tx, TitleCreateRequest req,
        ITenantContext caller, DateOnly paidAt, decimal fee, CancellationToken ct)
    {
        if (req.Installments.Length != 1)
            throw new ArgumentException("Immediate payment requires one installment.", nameof(req));

        var payment = new ImmediatePayment(caller, paidAt, fee, Guid.CreateVersion7());
        await InsertTitleAsync(tx, req, payment, ct);
        return payment.InstallmentId;
    }

    private static async Task<Guid> InsertTitleAsync(DbWriteTx tx, TitleCreateRequest req,
        ImmediatePayment? payment, CancellationToken ct)
    {
        var (number, code) = await tx.NextDocumentNumberAsync("financial_title", ct);
        var titleId = Guid.CreateVersion7();
        var total = Scale2(req.TotalAmount);

        var batch = new PgWriteBatch(tx);

        batch.Add("""
            insert into financial_title (
                company_uuid, id, number, code, kind, partner_id, description, category_id, store_id,
                issue_date, competence_date, total_amount, paid_amount, status, document_number,
                source_type, source_id, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $10, $11, 0, 'open', $12, $13, $14, $15, $16, $15, $16)
            """, [
            tx.TenantId,
            titleId,
            number,
            code,
            req.Kind,
            req.PartnerId.HasValue ? (object)req.PartnerId.Value : DBNull.Value,
            req.Description.Length > 255 ? req.Description[..255] : req.Description,
            req.CategoryId,
            req.StoreId.HasValue ? (object)req.StoreId.Value : DBNull.Value,
            req.IssueDate,
            total,
            req.DocumentNumber,
            req.SourceType,
            req.SourceId,
            tx.Now,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId
        ]);

        var count = checked((short)req.Installments.Length);
        for (short i = 0; i < count; i++)
        {
            var inst = req.Installments[i];
            batch.Add("""
                insert into financial_installment (
                    company_uuid, id, title_id, installment_number, installments_count, due_date, amount,
                    paid_amount, interest_amount, fine_amount, discount_amount, fee_amount, status,
                    payment_method_id, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, $3, $4, $5, $6, $7, 0, 0, 0, 0, 0, 'open', $8, $9, $10, $9, $10)
                """, [
                tx.TenantId,
                payment?.InstallmentId ?? Guid.CreateVersion7(),
                titleId,
                (short)(i + 1),
                count,
                inst.DueDate,
                Scale2(inst.Amount),
                inst.PaymentMethodId.HasValue ? (object)inst.PaymentMethodId.Value : DBNull.Value,
                tx.Now,
                tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId
            ]);
        }

        // Preserve the open-to-paid transitions observed by audit and sync triggers.
        if (payment is not null)
        {
            batch.Add("""
                update active_financial_installment
                set status = 'paid', paid_amount = amount, paid_at = $1, fee_amount = $2, updated_at = $3, updated_by = $4
                where tenant_id = $5 and company_uuid = $6 and id = $7 and title_id = $8 and deleted_at is null
                """, [
                payment.PaidAt,
                payment.Fee,
                tx.Now,
                payment.Caller.UserId,
                payment.Caller.TenantId,
                payment.Caller.CompanyUuid,
                payment.InstallmentId,
                titleId
            ]);

            batch.Add("""
                update active_financial_title
                set status = 'paid', paid_amount = total_amount, updated_at = $1, updated_by = $2
                where tenant_id = $3 and company_uuid = $4 and id = $5 and deleted_at is null
                """, [tx.Now, payment.Caller.UserId, payment.Caller.TenantId, payment.Caller.CompanyUuid, titleId]);
        }

        var affected = await batch.ExecuteAsync(ct);
        if (payment is not null && affected != 4)
            throw new InvalidOperationException("Immediate settlement did not update both records.");
        return titleId;
    }
}
