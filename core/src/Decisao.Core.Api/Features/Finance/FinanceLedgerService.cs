using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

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

/// <summary>
/// Atomic financial ledger service (transactions, account balance locking, titles & installments)
/// shared by Purchases, Sales, Cash Sessions, Service Orders, and Finance endpoints.
/// </summary>
public static partial class FinanceLedgerService
{
    public const string Credit = "credit";
    public const string Debit = "debit";

    public static decimal Scale2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static async Task<Guid?> FindSystemCategoryAsync(DbWriteTx tx, string code, CancellationToken ct)
    {
        var cmd = tx.Sql("select id from active_financial_category where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and code = $2 order by id limit 1");
        var res = await cmd.ExecuteScalarAsync([tx.TenantId, code], ct);
        return res is Guid g ? g : null;
    }

    public static async Task<Guid> PostTransactionAsync(DbWriteTx tx, FinancePosting entry, CancellationToken ct)
    {
        var amount = Scale2(entry.Amount);
        if (amount <= 0m)
            throw ProblemException.Invalid("amount", "O valor do lançamento deve ser maior que zero.");

        var lockCmd = tx.Sql("select current_balance from active_financial_account where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 for update");
        var currentObj = await lockCmd.ExecuteScalarAsync([tx.TenantId, entry.AccountId], ct);
        if (currentObj is not decimal currentBalance)
            throw ProblemException.Invalid("accountId", "Conta financeira não encontrada.");

        var nextBalance = entry.Direction == Credit
            ? Scale2(currentBalance + amount)
            : Scale2(currentBalance - amount);

        var id = Guid.CreateVersion7();
        var txDate = entry.TransactionDate ?? BusinessDate.Today;

        var batch = new PgWriteBatch(tx);

        batch.Add("""
            insert into financial_transaction (
                company_uuid, id, created_at, created_by, account_id, direction, amount, transaction_date,
                description, category_id, cost_center_id, partner_id, installment_id, transfer_id,
                cash_session_id, kind, reversal_of, reconciled, balance_after,
                principal_amount, interest_amount, fine_amount, discount_amount)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, false, $18, $19, $20, $21, $22)
            """, [
            tx.TenantId,
            id,
            DateTimeOffset.UtcNow,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            entry.AccountId,
            entry.Direction,
            amount,
            txDate,
            entry.Description.Length > 255 ? entry.Description[..255] : entry.Description,
            entry.CategoryId.HasValue ? (object)entry.CategoryId.Value : DBNull.Value,
            entry.CostCenterId.HasValue ? (object)entry.CostCenterId.Value : DBNull.Value,
            entry.PartnerId.HasValue ? (object)entry.PartnerId.Value : DBNull.Value,
            entry.InstallmentId.HasValue ? (object)entry.InstallmentId.Value : DBNull.Value,
            entry.TransferId.HasValue ? (object)entry.TransferId.Value : DBNull.Value,
            entry.CashSessionId.HasValue ? (object)entry.CashSessionId.Value : DBNull.Value,
            entry.Kind,
            entry.ReversalOf.HasValue ? (object)entry.ReversalOf.Value : DBNull.Value,
            nextBalance,
            entry.PrincipalAmount.HasValue ? (object)Scale2(entry.PrincipalAmount.Value) : DBNull.Value,
            entry.InterestAmount.HasValue ? (object)Scale2(entry.InterestAmount.Value) : DBNull.Value,
            entry.FineAmount.HasValue ? (object)Scale2(entry.FineAmount.Value) : DBNull.Value,
            entry.DiscountAmount.HasValue ? (object)Scale2(entry.DiscountAmount.Value) : DBNull.Value
        ]);

        batch.Add("""
            update active_financial_account
            set current_balance = $1, updated_at = $2, updated_by = $3
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
              and id = $5
            """, [
            nextBalance,
            tx.Now,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            tx.TenantId,
            entry.AccountId
        ]);

        await batch.ExecuteAsync(ct);
        return id;
    }

    public static async Task CancelTitlesBySourceAsync(DbWriteTx tx, string sourceType, Guid sourceId, string reason, CancellationToken ct)
    {
        var ids = new List<Guid>();
        {
            var sel = tx.Sql("""
                select id, status, paid_amount
                from active_financial_title
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and source_type = $2 and source_id = $3 and status <> 'cancelled'
                order by id for update
                """);
            await using var r = await sel.ExecuteReaderAsync([tx.TenantId, sourceType, sourceId], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var paid = r.GetDecimal(2);
                if (paid > 0m)
                    throw ProblemException.Conflict("title_has_settlements", "O título já tem baixas; estorne os lançamentos antes de cancelar.");
                ids.Add(r.GetGuid(0));
            }
        }

        if (ids.Count == 0) return;

        var batch = new PgWriteBatch(tx);
        batch.Add("""
            update active_financial_title
            set status = 'cancelled', cancelled_at = $1, cancel_reason = $2, updated_at = $1, updated_by = $3
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $4 and deleted_at is null)
              and id = any($5)
            """, [
            tx.Now,
            reason,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            tx.TenantId,
            ids.ToArray()
        ]);

        batch.Add("""
            update active_financial_installment
            set status = 'cancelled', updated_at = $1, updated_by = $2
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
              and title_id = any($4)
            """, [
            tx.Now,
            tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
            tx.TenantId,
            ids.ToArray()
        ]);

        await batch.ExecuteAsync(ct);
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

        var cmd = tx.Sql("select installments::text from active_payment_term where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2");
        var json = await cmd.ExecuteScalarAsync([tx.TenantId, paymentTermId.Value], ct) as string;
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
