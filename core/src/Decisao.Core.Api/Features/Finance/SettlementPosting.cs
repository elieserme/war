using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task AuditTouchedTitlesAsync(DbWriteTx tx, Dictionary<Guid, CrudRecord> beforeByTitle, CancellationToken ct)
    {
        foreach (var (titleId, before) in beforeByTitle)
        {
            var after = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, false, ct);
            if (after is null) continue;
            var beforeJson = GenericCrudEngine.BuildSnapshotJson(before);
            var afterJson = GenericCrudEngine.BuildSnapshotJson(after);
            if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
                await tx.AuditAsync("FinancialTitle", titleId, AuditRevType.Update, afterJson, ct);
        }
    }

    private static async Task<decimal> SettleInstallmentInTxAsync(
        DbWriteTx tx,
        Guid installmentId,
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
        Dictionary<Guid, CrudRecord> touchedTitles,
        CancellationToken ct)
    {
        Guid titleId, categoryId;
        Guid? partnerId, costCenterId;
        string kind, titleCode, titleDesc, titleStatus, instStatus;
        short instNum, instCount;
        decimal instAmount, instPaid, instCredit;

        await using (var sel = tx.CreateCommand("""
            select i.title_id, t.kind, t.code, t.description, t.category_id, t.cost_center_id, t.partner_id,
                   t.status, i.amount, i.paid_amount, i.status, i.installment_number, i.installments_count, i.credited_amount
            from active_financial_installment i
            join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.id = $2
            for update
            """))
        {
            sel.Parameters.AddWithValue(tx.TenantId);
            sel.Parameters.AddWithValue(installmentId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
            {
                if (fieldPrefix.Length > 0)
                    throw ProblemException.Invalid(fieldPrefix + "installmentId", "Parcela não encontrada.");
                throw ProblemException.NotFound();
            }
            titleId = r.GetGuid(0);
            kind = r.GetString(1);
            titleCode = r.GetString(2);
            titleDesc = r.GetString(3);
            categoryId = r.GetGuid(4);
            costCenterId = r.IsDBNull(5) ? null : r.GetGuid(5);
            partnerId = r.IsDBNull(6) ? null : r.GetGuid(6);
            titleStatus = r.GetString(7);
            instAmount = r.GetDecimal(8);
            instPaid = r.GetDecimal(9);
            instStatus = r.GetString(10);
            instNum = r.GetInt16(11);
            instCount = r.GetInt16(12);
            instCredit = r.GetDecimal(13);
        }

        if (!touchedTitles.ContainsKey(titleId))
        {
            var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, TitleSpec, titleId, false, ct);
            if (before is not null) touchedTitles[titleId] = before;
        }

        if (titleStatus == "cancelled" || instStatus == "cancelled")
            throw ProblemException.Conflict("invalid_status", $"O título {titleCode} está cancelado.");
        if (instStatus is not ("open" or "partial"))
            throw ProblemException.Conflict("invalid_status", "A parcela já está paga.");

        var remaining = FinanceLedgerService.Scale2(instAmount - instPaid - instCredit);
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

        var direction = kind == "receivable" ? FinanceLedgerService.Credit : FinanceLedgerService.Debit;

        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: accountId,
            Direction: direction,
            Amount: netCash,
            Kind: "settlement",
            Description: $"{titleDesc} ({instNum}/{instCount})",
            TransactionDate: settleDate,
            CategoryId: categoryId,
            CostCenterId: costCenterId,
            PartnerId: partnerId,
            InstallmentId: installmentId,
            PrincipalAmount: principal,
            InterestAmount: interest,
            FineAmount: fine,
            DiscountAmount: discount), ct);

        var nextPaid = FinanceLedgerService.Scale2(instPaid + principal);
        var nextInstStatus = nextPaid + instCredit >= instAmount ? "paid" : "partial";

        await using (var updInst = tx.CreateCommand("""
            update active_financial_installment
            set paid_amount = $1, interest_amount = interest_amount + $2, fine_amount = fine_amount + $3,
                discount_amount = discount_amount + $4, fee_amount = fee_amount + $5, status = $6,
                paid_at = $7, payment_method_id = coalesce($8, payment_method_id), updated_at = $9, updated_by = $10
            where tenant_id = public.core_tenant($11) and company_uuid = public.core_company($11) and id = $12
            """))
        {
            updInst.Parameters.AddWithValue(nextPaid);
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(interest));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fine));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(discount));
            updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fee));
            updInst.Parameters.AddWithValue(nextInstStatus);
            updInst.Parameters.AddWithValue(settleDate);
            updInst.Parameters.AddWithValue(paymentMethodId.HasValue ? (object)paymentMethodId.Value : DBNull.Value);
            updInst.Parameters.AddWithValue(tx.Now);
            updInst.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            updInst.Parameters.AddWithValue(tx.TenantId);
            updInst.Parameters.AddWithValue(installmentId);
            await updInst.ExecuteNonQueryAsync(ct);
        }

        await RefreshTitleStatusAsync(tx, titleId, ct);
        return netCash;
    }

    private static async Task RefreshTitleStatusAsync(DbWriteTx tx, Guid titleId, CancellationToken ct)
    {
        await using var updTitle = tx.CreateCommand("""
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
                where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and title_id = $4
            ) sub
            where t.tenant_id = public.core_tenant($3) and t.company_uuid = public.core_company($3) and t.id = $4
            """);
        updTitle.Parameters.AddWithValue(tx.Now);
        updTitle.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        updTitle.Parameters.AddWithValue(tx.TenantId);
        updTitle.Parameters.AddWithValue(titleId);
        await updTitle.ExecuteNonQueryAsync(ct);
    }
}
