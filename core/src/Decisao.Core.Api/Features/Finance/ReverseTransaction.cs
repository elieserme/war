using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static async Task<IResult> ReverseTransactionAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_transactions.reverse", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);
        Guid reversalId;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            var operation = FinancialOperation.From(tx, caller, body);
            if (await operation.ReplayAsync($"reverse/{id}", body, ct) is { } replay)
                return replay;
            Guid accountId;
            string direction, description, kind;
            decimal amount;
            Guid? categoryId, costCenterId, partnerId, installmentId, transferId, cashSessionId;
            decimal? principal, interest, fine, discount;
            DateTimeOffset? reversedAt;

            await using (var sel = tx.CreateCommand("""
                select account_id, direction, amount, description, kind, category_id, cost_center_id, partner_id,
                       installment_id, transfer_id, cash_session_id, principal_amount, interest_amount, fine_amount,
                       discount_amount, reversed_at
                from financial_transaction where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 for update
                """))
            {
                sel.Parameters.AddWithValue(caller.CompanyId);
                sel.Parameters.AddWithValue(id);
                await using var r = await sel.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
                accountId = r.GetGuid(0);
                direction = r.GetString(1);
                amount = r.GetDecimal(2);
                description = r.GetString(3);
                kind = r.GetString(4);
                categoryId = r.IsDBNull(5) ? null : r.GetGuid(5);
                costCenterId = r.IsDBNull(6) ? null : r.GetGuid(6);
                partnerId = r.IsDBNull(7) ? null : r.GetGuid(7);
                installmentId = r.IsDBNull(8) ? null : r.GetGuid(8);
                transferId = r.IsDBNull(9) ? null : r.GetGuid(9);
                cashSessionId = r.IsDBNull(10) ? null : r.GetGuid(10);
                principal = r.IsDBNull(11) ? null : r.GetDecimal(11);
                interest = r.IsDBNull(12) ? null : r.GetDecimal(12);
                fine = r.IsDBNull(13) ? null : r.GetDecimal(13);
                discount = r.IsDBNull(14) ? null : r.GetDecimal(14);
                reversedAt = r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15);
            }

            if (kind is "reversal" or "transfer")
                throw ProblemException.Conflict("not_reversible", kind == "transfer" ? "Estorne a transferência excluindo-a." : "Um estorno não é estornado.");
            if (reversedAt.HasValue)
                throw ProblemException.Conflict("already_reversed", "Este lançamento já foi estornado.");

            var opposite = direction == FinanceLedgerService.Credit ? FinanceLedgerService.Debit : FinanceLedgerService.Credit;
            reversalId = await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                AccountId: accountId,
                Direction: opposite,
                Amount: amount,
                Kind: "reversal",
                Description: $"Estorno: {description}",
                TransactionDate: TodayLocal(),
                CategoryId: categoryId,
                CostCenterId: costCenterId,
                PartnerId: partnerId,
                InstallmentId: installmentId,
                TransferId: transferId,
                CashSessionId: cashSessionId,
                ReversalOf: id), ct);

            await using (var mark = tx.CreateCommand("update financial_transaction set reversed_at = $1 where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and id = $3"))
            {
                mark.Parameters.AddWithValue(tx.Now);
                mark.Parameters.AddWithValue(caller.CompanyId);
                mark.Parameters.AddWithValue(id);
                await mark.ExecuteNonQueryAsync(ct);
            }

            if (kind == "settlement" && installmentId.HasValue)
            {
                Guid? titleId = null;
                await using (var tidCmd = tx.CreateCommand("select title_id from active_financial_installment where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 for update"))
                {
                    tidCmd.Parameters.AddWithValue(caller.CompanyId);
                    tidCmd.Parameters.AddWithValue(installmentId.Value);
                    if (await tidCmd.ExecuteScalarAsync(ct) is Guid g) titleId = g;
                }

                if (titleId.HasValue)
                {
                    var before = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, titleId.Value, true, ct);
                    // Reopening this principal would count the same refund twice.
                    if (before?.GetString("sourceType") == "purchase_receipt" && before.GetGuid("sourceId") is Guid receiptId)
                    {
                        await using var credit = tx.CreateCommand("""
                            select 1 from active_financial_title where tenant_id = public.core_tenant($1)
                              and company_uuid = public.core_company($1) and source_type = 'purchase_return'
                              and source_id = $2 and status <> 'cancelled' limit 1
                            """);
                        credit.Parameters.AddWithValue(caller.CompanyId);
                        credit.Parameters.AddWithValue(receiptId);
                        if (await credit.ExecuteScalarAsync(ct) != null)
                            throw ProblemException.Conflict("supplier_credit", "Compra com crédito de devolução vinculado.");
                    }
                    await using (var updInst = tx.CreateCommand("""
                        update active_financial_installment
                        set paid_amount = greatest(paid_amount - $1, 0),
                            interest_amount = greatest(interest_amount - $2, 0),
                            fine_amount = greatest(fine_amount - $3, 0),
                            discount_amount = greatest(discount_amount - $4, 0),
                            status = case
                                when status = 'cancelled' then 'cancelled'
                                when greatest(paid_amount - $1, 0) = 0 and credited_amount = 0 then 'open'
                                else 'partial'
                            end,
                            paid_at = case when greatest(paid_amount - $1, 0) = 0 then null else paid_at end,
                            updated_at = $5, updated_by = $6
                        where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and id = $8
                        """))
                    {
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(principal ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(interest ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(fine ?? 0m));
                        updInst.Parameters.AddWithValue(FinanceLedgerService.Scale2(discount ?? 0m));
                        updInst.Parameters.AddWithValue(tx.Now);
                        updInst.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                        updInst.Parameters.AddWithValue(caller.CompanyId);
                        updInst.Parameters.AddWithValue(installmentId.Value);
                        await updInst.ExecuteNonQueryAsync(ct);
                    }

                    await RefreshTitleStatusAsync(tx, titleId.Value, ct);
                    if (before is not null)
                    {
                        var after = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, TitleSpec, titleId.Value, false, ct);
                        if (after is not null)
                            await tx.AuditAsync("FinancialTitle", titleId.Value, AuditRevType.Update, GenericCrudEngine.BuildSnapshotJson(after), ct);
                    }
                }
            }

            FinancialTransactionResponse reversal;
            await using (var read = tx.CreateCommand($"""
                select {TransactionSelectCols} from financial_transaction
                where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null
                """))
            {
                read.Parameters.AddWithValue(caller.TenantId);
                read.Parameters.AddWithValue(caller.CompanyUuid);
                read.Parameters.AddWithValue(reversalId);
                await using var row = await read.ExecuteReaderAsync(ct);
                if (!await row.ReadAsync(ct)) throw ProblemException.NotFound();
                reversal = ReadTransaction(row);
            }
            return await operation.CommitAsync(reversal, AppJsonContext.Default.FinancialTransactionResponse, ct);
        }
    }
}
