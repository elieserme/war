using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Finance;

public sealed record FinancePosting(
    Guid AccountId,
    string Direction, // "credit" | "debit"
    decimal Amount,
    string Kind,
    string Description,
    DateOnly? TransactionDate = null,
    Guid? CategoryId = null,
    Guid? CostCenterId = null,
    Guid? PartnerId = null,
    Guid? InstallmentId = null,
    Guid? TransferId = null,
    Guid? CashSessionId = null,
    Guid? ReversalOf = null,
    decimal? PrincipalAmount = null,
    decimal? InterestAmount = null,
    decimal? FineAmount = null,
    decimal? DiscountAmount = null);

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

/// <summary>
/// Atomic financial ledger service (transactions, account balance locking, titles & installments)
/// shared by Purchases, Sales, Cash Sessions, Service Orders, and Finance endpoints.
/// </summary>
public static class FinanceLedgerService
{
    public const string Credit = "credit";
    public const string Debit = "debit";

    public static decimal Scale2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static async Task<Guid?> FindSystemCategoryAsync(DbWriteTx tx, string code, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select id from active_financial_category where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and code = $2 order by id limit 1");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(code);
        var res = await cmd.ExecuteScalarAsync(ct);
        return res is Guid g ? g : null;
    }

    public static async Task<Guid> PostTransactionAsync(DbWriteTx tx, FinancePosting entry, CancellationToken ct)
    {
        var amount = Scale2(entry.Amount);
        if (amount <= 0m)
            throw ProblemException.Invalid("amount", "O valor do lançamento deve ser maior que zero.");

        await using var lockCmd = tx.CreateCommand("select current_balance from active_financial_account where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 for update");
        lockCmd.Parameters.AddWithValue(tx.TenantId);
        lockCmd.Parameters.AddWithValue(entry.AccountId);
        var currentObj = await lockCmd.ExecuteScalarAsync(ct);
        if (currentObj is not decimal currentBalance)
            throw ProblemException.Invalid("accountId", "Conta financeira não encontrada.");

        var nextBalance = entry.Direction == Credit
            ? Scale2(currentBalance + amount)
            : Scale2(currentBalance - amount);

        var id = Guid.CreateVersion7();
        var txDate = entry.TransactionDate ?? DateOnly.FromDateTime(DateTime.UtcNow);

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        var ins = new NpgsqlBatchCommand("""
            insert into financial_transaction (
                company_uuid, id, created_at, created_by, account_id, direction, amount, transaction_date,
                description, category_id, cost_center_id, partner_id, installment_id, transfer_id,
                cash_session_id, kind, reversal_of, reconciled, balance_after,
                principal_amount, interest_amount, fine_amount, discount_amount)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, false, $18, $19, $20, $21, $22)
            """);
        ins.Parameters.AddWithValue(tx.TenantId);
        ins.Parameters.AddWithValue(id);
        ins.Parameters.AddWithValue(DateTimeOffset.UtcNow);
        ins.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        ins.Parameters.AddWithValue(entry.AccountId);
        ins.Parameters.AddWithValue(entry.Direction);
        ins.Parameters.AddWithValue(amount);
        ins.Parameters.AddWithValue(txDate);
        ins.Parameters.AddWithValue(entry.Description.Length > 255 ? entry.Description[..255] : entry.Description);
        ins.Parameters.AddWithValue(entry.CategoryId.HasValue ? (object)entry.CategoryId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.CostCenterId.HasValue ? (object)entry.CostCenterId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.PartnerId.HasValue ? (object)entry.PartnerId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.InstallmentId.HasValue ? (object)entry.InstallmentId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.TransferId.HasValue ? (object)entry.TransferId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.CashSessionId.HasValue ? (object)entry.CashSessionId.Value : DBNull.Value);
        ins.Parameters.AddWithValue(entry.Kind);
        ins.Parameters.AddWithValue(entry.ReversalOf.HasValue ? (object)entry.ReversalOf.Value : DBNull.Value);
        ins.Parameters.AddWithValue(nextBalance);
        ins.Parameters.AddWithValue(entry.PrincipalAmount.HasValue ? (object)Scale2(entry.PrincipalAmount.Value) : DBNull.Value);
        ins.Parameters.AddWithValue(entry.InterestAmount.HasValue ? (object)Scale2(entry.InterestAmount.Value) : DBNull.Value);
        ins.Parameters.AddWithValue(entry.FineAmount.HasValue ? (object)Scale2(entry.FineAmount.Value) : DBNull.Value);
        ins.Parameters.AddWithValue(entry.DiscountAmount.HasValue ? (object)Scale2(entry.DiscountAmount.Value) : DBNull.Value);
        batch.BatchCommands.Add(ins);

        var upd = new NpgsqlBatchCommand("""
            update active_financial_account
            set current_balance = $1, updated_at = $2, updated_by = $3
            where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
            """);
        upd.Parameters.AddWithValue(nextBalance);
        upd.Parameters.AddWithValue(tx.Now);
        upd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        upd.Parameters.AddWithValue(tx.TenantId);
        upd.Parameters.AddWithValue(entry.AccountId);
        batch.BatchCommands.Add(upd);

        await batch.ExecuteNonQueryAsync(ct);
        return id;
    }

    public static async Task<Guid> CreateTitleAsync(DbWriteTx tx, TitleCreateRequest req, CancellationToken ct)
    {
        var (number, code) = await tx.NextDocumentNumberAsync("financial_title", ct);
        var titleId = Guid.CreateVersion7();
        var total = Scale2(req.TotalAmount);

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        var tCmd = new NpgsqlBatchCommand("""
            insert into financial_title (
                company_uuid, id, number, code, kind, partner_id, description, category_id, store_id,
                issue_date, competence_date, total_amount, paid_amount, status, document_number,
                source_type, source_id, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $10, $11, 0, 'open', $12, $13, $14, $15, $16, $15, $16)
            """);
        tCmd.Parameters.AddWithValue(tx.TenantId);
        tCmd.Parameters.AddWithValue(titleId);
        tCmd.Parameters.AddWithValue(number);
        tCmd.Parameters.AddWithValue(code);
        tCmd.Parameters.AddWithValue(req.Kind);
        tCmd.Parameters.AddWithValue(req.PartnerId.HasValue ? (object)req.PartnerId.Value : DBNull.Value);
        tCmd.Parameters.AddWithValue(req.Description.Length > 255 ? req.Description[..255] : req.Description);
        tCmd.Parameters.AddWithValue(req.CategoryId);
        tCmd.Parameters.AddWithValue(req.StoreId.HasValue ? (object)req.StoreId.Value : DBNull.Value);
        tCmd.Parameters.AddWithValue(req.IssueDate);
        tCmd.Parameters.AddWithValue(total);
        tCmd.Parameters.AddWithValue((object?)req.DocumentNumber ?? DBNull.Value);
        tCmd.Parameters.AddWithValue(req.SourceType);
        tCmd.Parameters.AddWithValue(req.SourceId);
        tCmd.Parameters.AddWithValue(tx.Now);
        tCmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        batch.BatchCommands.Add(tCmd);

        var count = (short)req.Installments.Length;
        for (short i = 0; i < count; i++)
        {
            var inst = req.Installments[i];
            var iCmd = new NpgsqlBatchCommand("""
                insert into financial_installment (
                    company_uuid, id, title_id, installment_number, installments_count, due_date, amount,
                    paid_amount, interest_amount, fine_amount, discount_amount, fee_amount, status,
                    payment_method_id, created_at, created_by, updated_at, updated_by)
                values (public.core_company($1), $2, $3, $4, $5, $6, $7, 0, 0, 0, 0, 0, 'open', $8, $9, $10, $9, $10)
                """);
            iCmd.Parameters.AddWithValue(tx.TenantId);
            iCmd.Parameters.AddWithValue(Guid.CreateVersion7());
            iCmd.Parameters.AddWithValue(titleId);
            iCmd.Parameters.AddWithValue((short)(i + 1));
            iCmd.Parameters.AddWithValue(count);
            iCmd.Parameters.AddWithValue(inst.DueDate);
            iCmd.Parameters.AddWithValue(Scale2(inst.Amount));
            iCmd.Parameters.AddWithValue(inst.PaymentMethodId.HasValue ? (object)inst.PaymentMethodId.Value : DBNull.Value);
            iCmd.Parameters.AddWithValue(tx.Now);
            iCmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            batch.BatchCommands.Add(iCmd);
        }

        await batch.ExecuteNonQueryAsync(ct);
        return titleId;
    }

    public static async Task CancelTitlesBySourceAsync(DbWriteTx tx, string sourceType, Guid sourceId, string reason, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await using (var sel = tx.CreateCommand("""
            select id, status, paid_amount
            from active_financial_title
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and source_type = $2 and source_id = $3 and status <> 'cancelled'
            order by id for update
            """))
        {
            sel.Parameters.AddWithValue(tx.TenantId);
            sel.Parameters.AddWithValue(sourceType);
            sel.Parameters.AddWithValue(sourceId);
            await using var r = await sel.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var paid = r.GetDecimal(2);
                if (paid > 0m)
                    throw ProblemException.Conflict("title_has_settlements", "O título já tem baixas; estorne os lançamentos antes de cancelar.");
                ids.Add(r.GetGuid(0));
            }
        }

        if (ids.Count == 0) return;

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        var updTitles = new NpgsqlBatchCommand("""
            update active_financial_title
            set status = 'cancelled', cancelled_at = $1, cancel_reason = $2, updated_at = $1, updated_by = $3
            where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = any($5)
            """);
        updTitles.Parameters.AddWithValue(tx.Now);
        updTitles.Parameters.AddWithValue(reason);
        updTitles.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        updTitles.Parameters.AddWithValue(tx.TenantId);
        updTitles.Parameters.AddWithValue(ids.ToArray());
        batch.BatchCommands.Add(updTitles);

        var updInst = new NpgsqlBatchCommand("""
            update active_financial_installment
            set status = 'cancelled', updated_at = $1, updated_by = $2
            where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and title_id = any($4)
            """);
        updInst.Parameters.AddWithValue(tx.Now);
        updInst.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        updInst.Parameters.AddWithValue(tx.TenantId);
        updInst.Parameters.AddWithValue(ids.ToArray());
        batch.BatchCommands.Add(updInst);

        await batch.ExecuteNonQueryAsync(ct);
    }

    public static async Task<(DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[]> BuildInstallmentsFromTermAsync(
        DbWriteTx tx,
        Guid? paymentTermId,
        DateOnly baseDate,
        decimal totalAmount,
        CancellationToken ct)
    {
        var total = Scale2(totalAmount);
        if (paymentTermId is null)
            return [(baseDate.AddDays(30), total, null)];

        await using var cmd = tx.CreateCommand("select installments::text from active_payment_term where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(paymentTermId.Value);
        var json = await cmd.ExecuteScalarAsync(ct) as string;
        if (string.IsNullOrWhiteSpace(json))
            return [(baseDate.AddDays(30), total, null)];

        var list = new List<(int Days, decimal Percent)>();
        using (var doc = JsonDocument.Parse(json))
        {
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                var days = elem.TryGetProperty("days", out var d) ? d.GetInt32() : 0;
                decimal pct = 0m;
                if (elem.TryGetProperty("percent", out var p))
                {
                    if (p.ValueKind == JsonValueKind.Number) pct = p.GetDecimal();
                    else if (p.ValueKind == JsonValueKind.String && decimal.TryParse(p.GetString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var ps))
                        pct = ps;
                }
                list.Add((days, pct));
            }
        }

        if (list.Count == 0)
            return [(baseDate.AddDays(30), total, null)];

        var result = new (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[list.Count];
        var allocated = 0m;
        for (var i = 0; i < list.Count; i++)
        {
            var amt = Math.Truncate(total * (list[i].Percent / 100m) * 100m) / 100m;
            allocated += amt;
            result[i] = (baseDate.AddDays(list[i].Days), amt, null);
        }
        var diff = Scale2(total - allocated);
        if (diff != 0m)
            result[0] = (result[0].DueDate, Scale2(result[0].Amount + diff), result[0].PaymentMethodId);
        return result;
    }

    public static (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] SplitEqualInstallments(
        DateOnly firstDueDate,
        int count,
        decimal totalAmount,
        Guid? paymentMethodId)
    {
        var n = Math.Max(count, 1);
        var total = Scale2(totalAmount);
        var result = new (DateOnly, decimal, Guid?)[n];
        var baseShare = Math.Floor((total / n) * 100m) / 100m;
        var remainder = Scale2(total - (baseShare * n));

        for (var i = 0; i < n; i++)
        {
            var amt = i == 0 ? Scale2(baseShare + remainder) : baseShare;
            result[i] = (firstDueDate.AddMonths(i), amt, paymentMethodId);
        }
        return result;
    }
}
