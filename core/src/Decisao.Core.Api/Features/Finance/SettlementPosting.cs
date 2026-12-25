using Dapper;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task AuditTitleAsync(DbWriteTx tx, Guid titleId, CrudRecord? before, CancellationToken ct)
    {
        var after = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, false, ct)
            ?? throw ProblemException.NotFound();
        var afterJson = GenericCrudEngine.BuildSnapshotJson(after);
        if (before is null || !string.Equals(GenericCrudEngine.BuildSnapshotJson(before), afterJson, StringComparison.Ordinal))
            await tx.AuditAsync("FinancialTitle", titleId, AuditRevType.Update, afterJson, ct);
    }

    internal sealed record SettlementSource(Guid TitleId, string Kind, string Code, string Description,
        Guid CategoryId, Guid? CostCenterId, Guid? PartnerId, string TitleStatus, decimal Amount,
        decimal Paid, string Status, short Number, short Installments, decimal Credit);

    [DapperAot]
    private static async Task SettleInstallmentInTxAsync(
        DbWriteTx tx,
        FinanceKey key,
        Guid accountId,
        decimal? principalOverride,
        decimal? expectedRemaining,
        decimal interest,
        decimal fine,
        decimal discount,
        decimal fee,
        DateOnly? paidAt,
        Guid? paymentMethodId,
        string fieldPrefix,
        Dictionary<Guid, CrudRecord>? batchTitles)
    {
        var ct = key.CancellationToken;
        var part = await tx.Connection.QuerySingleOrDefaultAsync<SettlementSource>("""
            select i.title_id as TitleId, t.kind, t.code, t.description, t.category_id as CategoryId,
                   t.cost_center_id as CostCenterId, t.partner_id as PartnerId, t.status as TitleStatus,
                   i.amount, i.paid_amount as Paid, i.status, i.installment_number as Number,
                   i.installments_count as Installments, i.credited_amount as Credit
            from active_financial_installment i
            join active_financial_title t on t.tenant_id = i.tenant_id and t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = @TenantId and i.company_uuid = @CompanyUuid and i.id = @Id
            for update
            """, key, tx.Transaction);
        if (part is null)
        {
            if (fieldPrefix.Length > 0)
                throw ProblemException.Invalid(fieldPrefix + "installmentId", "Parcela não encontrada.");
            throw ProblemException.NotFound();
        }

        if (batchTitles is not null && !batchTitles.ContainsKey(part.TitleId))
        {
            var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, part.TitleId, false, ct);
            if (before is not null) batchTitles[part.TitleId] = before;
        }

        if (part.TitleStatus == "cancelled" || part.Status == "cancelled")
            throw ProblemException.Conflict("invalid_status", $"O título {part.Code} está cancelado.");
        if (part.Status is not ("open" or "partial"))
            throw ProblemException.Conflict("invalid_status", "A parcela já está paga.");

        var remaining = FinanceLedgerService.Scale2(part.Amount - part.Paid - part.Credit);
        if (expectedRemaining.HasValue && expectedRemaining.Value != remaining)
            throw ProblemException.Conflict("installment_changed", "O saldo da parcela mudou. Atualize a lista antes de continuar.");
        var principal = FinanceLedgerService.Scale2(principalOverride ?? remaining);
        if (principal <= 0m || principal > remaining)
            throw ProblemException.Invalid(fieldPrefix + "amount", $"O valor deve ser maior que zero e até {Plain(remaining)}.");

        var netCash = FinanceLedgerService.Scale2(principal + interest + fine - discount - fee);
        if (netCash <= 0m)
            throw ProblemException.Invalid(fieldPrefix + "discount", "O desconto deve ser menor que o valor da baixa.");

        var today = TodayLocal();
        var settleDate = paidAt ?? today;
        if (settleDate > today)
            throw ProblemException.Invalid(fieldPrefix + "paidAt", "A data da baixa não pode ser futura.");

        var direction = part.Kind == "receivable" ? FinanceLedgerService.Credit : FinanceLedgerService.Debit;

        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: accountId,
            Direction: direction,
            Amount: netCash,
            Kind: "settlement",
            Description: $"{part.Description} ({part.Number}/{part.Installments})",
            TransactionDate: settleDate,
            CategoryId: part.CategoryId,
            CostCenterId: part.CostCenterId,
            PartnerId: part.PartnerId,
            InstallmentId: key.Id,
            PrincipalAmount: principal,
            InterestAmount: interest,
            FineAmount: fine,
            DiscountAmount: discount), ct);

        var nextPaid = FinanceLedgerService.Scale2(part.Paid + principal);
        var nextInstStatus = nextPaid + part.Credit >= part.Amount ? "paid" : "partial";

        await tx.Sql("""
            update active_financial_installment
            set paid_amount = $1, interest_amount = interest_amount + $2, fine_amount = fine_amount + $3,
                discount_amount = discount_amount + $4, fee_amount = fee_amount + $5, status = $6,
                paid_at = $7, payment_method_id = coalesce($8, payment_method_id), updated_at = $9, updated_by = $10
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $11 and deleted_at is null)
              and id = $12
            """).ExecuteAsync([
            nextPaid,
            FinanceLedgerService.Scale2(interest),
            FinanceLedgerService.Scale2(fine),
            FinanceLedgerService.Scale2(discount),
            FinanceLedgerService.Scale2(fee),
            nextInstStatus,
            settleDate,
            paymentMethodId.HasValue ? (object)paymentMethodId.Value : DBNull.Value,
            tx.Now,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            tx.TenantId,
            key.Id
        ], ct);

        await RefreshTitleStatusAsync(tx, part.TitleId, ct);

        // A positive principal always changes the paid amount. Batches audit each title once after all items.
        if (batchTitles is null)
            await AuditTitleAsync(tx, part.TitleId, null, ct);
    }

    private static async Task RefreshTitleStatusAsync(DbWriteTx tx, Guid titleId, CancellationToken ct)
    {
        await tx.Sql("""
            update active_financial_title t
            set paid_amount = sub.paid, credited_amount = sub.credited,
                status = case
                    when t.status = 'cancelled' then 'cancelled'
                    when sub.credited = t.total_amount then 'credited'
                    when sub.all_paid then 'paid'
                    when sub.paid + sub.credited > 0 then 'partial'
                    else 'open'
                end,
                updated_at = $1, updated_by = $2
            from (
                select coalesce(sum(paid_amount), 0) as paid,
                       sum(credited_amount) as credited,
                       bool_and(status in ('paid', 'credited')) as all_paid
                from active_financial_installment
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
                  and title_id = $4
            ) sub
            where (t.tenant_id, t.company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
              and t.id = $4
            """).ExecuteAsync([tx.Now, tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId, tx.TenantId, titleId], ct);
    }
}
