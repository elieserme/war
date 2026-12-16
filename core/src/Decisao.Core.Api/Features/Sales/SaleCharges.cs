using System.Globalization;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Sales;

/// <summary>
/// The money of a sale (port of api/internal/sales/charges.go, 04 §11.3): the payments must add up
/// to the total (cash may give change); cash needs the operator's open cash session in the store
/// when the company requires it. Each payment becomes a receivable of the document: open (store
/// credit, bank slip) or settled at once in the account of its method (cash in the session's),
/// less the fee.
/// </summary>
public static class SaleCharges
{
    /// <summary>The category of the revenue of a sale and of the card fees (finance.SalesCategory, CardFeesCategory)</summary>
    public const string SalesCategory = "1.01";
    public const string CardFeesCategory = "2.11";

    /// <summary>What is charged: the document (sourceType, sourceId, label as "Venda PV-000001")</summary>
    public sealed record Charge(
        string SourceType,
        Guid SourceId,
        string Label,
        Guid? Customer,
        Guid Store,
        DateOnly IssueDate,
        Guid? PaymentTerm,
        decimal Total,
        string CategoryCode,
        // Made without connection: it joins the session open at that time, even one closed since (13 §3.3)
        DateTimeOffset? OfflineAt);

    public sealed record Payment(Guid? Method, decimal Amount, int Installments, decimal? Received, DateOnly? FirstDueDate);

    public sealed record Method(
        Guid Id, string Name, string Kind, Guid? FinancialAccountId, decimal FeePercent, int DaysToSettle,
        short MaxInstallments, bool GeneratesReceivable, bool AllowsChange, bool Active);

    /// <summary>The cash session a document joins; for a document made offline it may be closed by now</summary>
    public sealed record Session(Guid Id, Guid FinancialAccountId, bool Closed);

    public sealed record Checked(IReadOnlyList<Method> Methods, decimal Change, Session? Session);

    public static async Task<Method?> FindMethodAsync(DbWriteTx tx, Guid id, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                   generates_receivable, allows_change, active
            from payment_method where tenant_id = $1 and id = $2
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Method(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3),
            r.GetDecimal(4), r.GetInt32(5), r.GetInt16(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9));
    }

    public static async Task<Checked> CheckPaymentsAsync(DbWriteTx tx, Charge charge, IReadOnlyList<Payment> payments, CancellationToken ct)
    {
        var methods = new List<Method>(payments.Count);
        decimal paid = 0m, change = 0m;
        for (var i = 0; i < payments.Count; i++)
        {
            var payment = payments[i];
            var field = $"payments[{i}].";
            var method = payment.Method is { } id ? await FindMethodAsync(tx, id, ct) : null;
            if (method is null || !method.Active)
                throw ProblemException.Invalid(field + "paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            if (payment.Installments > method.MaxInstallments)
                throw ProblemException.Invalid(field + "installments", $"{method.Name} aceita até {method.MaxInstallments} parcelas.");
            if (method.GeneratesReceivable && charge.Customer is null)
                throw ProblemException.Invalid("customerId", method.Name + " exige o cliente.");
            if (payment.Received is { } received)
            {
                if (!method.AllowsChange)
                    throw ProblemException.Invalid(field + "receivedAmount", method.Name + " não dá troco.");
                if (received < payment.Amount)
                    throw ProblemException.Invalid(field + "receivedAmount", "O valor recebido é menor que o pagamento.");
                change += received - payment.Amount;
            }
            paid += payment.Amount;
            methods.Add(method);
        }
        if (paid != charge.Total)
            throw ProblemException.Invalid("payments",
                $"A soma dos pagamentos ({Plain(paid)}) deve ser igual ao total ({Plain(charge.Total)}).");

        // The document joins the operator's open session; its cash goes to the session's account
        var cash = methods.Any(m => m.Kind == "cash");
        Session? session = null;
        if (charge.OfflineAt is { } at)
            session = await SessionAtAsync(tx, charge.Store, at, ct);
        if (session is null)
        {
            // The company's requireCashSession (02 §11, 04 §11.3); without it, a sale with no open
            // session takes its cash to the account of the payment method
            var required = cash && (await CompanyParityEndpoints.LoadSettingsAsync(tx, ct)).RequireCashSession;
            session = required ? await OpenSessionAsync(tx, charge.Store, ct) : await FindSessionAsync(tx, charge.Store, ct);
        }
        return new Checked(methods, FinanceLedgerService.Scale2(change), session);
    }

    /// <summary>The open cash session of the user in the store (409 cash_session_required)</summary>
    public static async Task<Session> OpenSessionAsync(DbWriteTx tx, Guid store, CancellationToken ct) =>
        await FindSessionAsync(tx, store, ct)
        ?? throw ProblemException.Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.");

    public static async Task<Session?> FindSessionAsync(DbWriteTx tx, Guid store, CancellationToken ct)
    {
        // Shared: the session is not closed while a document takes its money
        await using var cmd = tx.CreateCommand("""
            select id, financial_account_id from cash_session
            where tenant_id = $1 and operator_id = $2 and store_id = $3 and status = 'open' for share
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(tx.ActorId);
        cmd.Parameters.AddWithValue(store);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new Session(r.GetGuid(0), r.GetGuid(1), false) : null;
    }

    /// <summary>
    /// The session of the user in the store that was open at the time (null: none). Locked for
    /// update, not shared: a closed one is changed when a document joins it late (LateAsync).
    /// </summary>
    public static async Task<Session?> SessionAtAsync(DbWriteTx tx, Guid store, DateTimeOffset at, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select id, financial_account_id, status from cash_session
            where tenant_id = $1 and operator_id = $2 and store_id = $3 and opened_at <= $4
              and (closed_at is null or closed_at >= $4)
            order by opened_at desc limit 1 for update
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(tx.ActorId);
        cmd.Parameters.AddWithValue(store);
        cmd.Parameters.AddWithValue(at);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? new Session(r.GetGuid(0), r.GetGuid(1), r.GetString(2) == "closed") : null;
    }

    public static async Task CollectAsync(DbWriteTx tx, Charge charge, IReadOnlyList<Payment> payments, Checked check, CancellationToken ct)
    {
        for (var i = 0; i < payments.Count; i++)
            await CollectOneAsync(tx, charge, payments[i], check.Methods[i], check.Session, $"payments[{i}].", ct);
    }

    private static async Task<Guid> CategoryAsync(DbWriteTx tx, Charge charge, string field, CancellationToken ct) =>
        await FinanceLedgerService.FindSystemCategoryAsync(tx, charge.CategoryCode, ct)
        ?? throw ProblemException.Invalid(field, $"O plano de contas não tem a categoria {charge.CategoryCode}.");

    private static async Task CollectOneAsync(DbWriteTx tx, Charge charge, Payment payment, Method method, Session? session, string field, CancellationToken ct)
    {
        var category = await CategoryAsync(tx, charge, field + "paymentMethodId", ct);
        var description = $"{charge.Label} ({method.Name})";
        var today = LocalDates.Today();
        var amount = payment.Amount;

        if (method.GeneratesReceivable)
        {
            (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] dues;
            if (charge.PaymentTerm is { } term && payment.Installments == 1 && await TermExistsAsync(tx, term, ct))
                dues = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, term, charge.IssueDate, amount, ct);
            else
                dues = FinanceLedgerService.SplitEqualInstallments(
                    payment.FirstDueDate ?? today.AddDays(30), Math.Max(payment.Installments, 1), amount, method.Id);
            for (var i = 0; i < dues.Length; i++)
                dues[i].PaymentMethodId = method.Id;
            await CreateTitleAsync(tx, charge, description, category, amount, dues, ct);
            return;
        }

        var inSession = method.Kind == "cash" ? session : null;
        var account = inSession?.FinancialAccountId ?? method.FinancialAccountId
            ?? throw ProblemException.Invalid(field + "paymentMethodId",
                $"{method.Name} não tem conta financeira: informe-a na forma de pagamento.");

        var due = (DueDate: today.AddDays(Math.Max(method.DaysToSettle, 0)), Amount: amount, PaymentMethodId: (Guid?)method.Id);
        var titleId = await CreateTitleAsync(tx, charge, description, category, amount, [due], ct);
        var installmentId = await FirstInstallmentAsync(tx, titleId, ct);
        await FinanceEndpoints.SettleInstallmentInTxAsync(tx, installmentId, account, null, 0m, 0m, 0m, 0m, today,
            method.Id, ct, inSession?.Id);

        if (method.FeePercent > 0m)
        {
            var fee = FinanceLedgerService.Scale2(amount * method.FeePercent / 100m);
            if (fee > 0m)
            {
                var fees = await FinanceLedgerService.FindSystemCategoryAsync(tx, CardFeesCategory, ct);
                await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                    AccountId: account,
                    Direction: FinanceLedgerService.Debit,
                    Amount: fee,
                    Kind: "fee",
                    Description: $"Taxa {method.Name} — {charge.Label}",
                    TransactionDate: today,
                    CategoryId: fees,
                    InstallmentId: installmentId), ct);
                await using var upd = tx.CreateCommand(
                    "update financial_installment set fee_amount = $1, updated_at = $2, updated_by = $3 where tenant_id = $4 and id = $5");
                upd.Parameters.AddWithValue(fee);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(tx.ActorId);
                upd.Parameters.AddWithValue(tx.TenantId);
                upd.Parameters.AddWithValue(installmentId);
                await upd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static Task<Guid> CreateTitleAsync(DbWriteTx tx, Charge charge, string description, Guid category, decimal amount,
        (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] dues, CancellationToken ct) =>
        FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
            Kind: "receivable",
            PartnerId: charge.Customer,
            Description: description,
            CategoryId: category,
            StoreId: charge.Store,
            IssueDate: charge.IssueDate,
            TotalAmount: amount,
            SourceType: charge.SourceType,
            SourceId: charge.SourceId,
            DocumentNumber: null,
            Installments: dues), ct);

    private static async Task<bool> TermExistsAsync(DbWriteTx tx, Guid term, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select exists (select 1 from payment_term where tenant_id = $1 and id = $2)");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(term);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    private static async Task<Guid> FirstInstallmentAsync(DbWriteTx tx, Guid titleId, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand(
            "select id from financial_installment where tenant_id = $1 and title_id = $2 order by installment_number limit 1");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(titleId);
        return (Guid)(await cmd.ExecuteScalarAsync(ct))!;
    }

    /// <summary>
    /// A document joined a session closed since (an offline sale synced late, Go's sales.Late):
    /// the cash expected moves, and the surplus or shortage posted at the closing with it.
    /// </summary>
    public static async Task LateAsync(DbWriteTx tx, Guid sessionId, CancellationToken ct)
    {
        Guid account;
        decimal opening, before, declared, late;
        await using (var cmd = tx.CreateCommand("""
            select financial_account_id, opening_amount, coalesce(closing_amount_expected, 0),
                   coalesce(closing_amount_declared, 0), late_cash
            from cash_session where tenant_id = $1 and id = $2 for update
            """))
        {
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(sessionId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw new InvalidOperationException($"no cash session {sessionId}");
            account = r.GetGuid(0);
            opening = r.GetDecimal(1);
            before = r.GetDecimal(2);
            declared = r.GetDecimal(3);
            late = r.GetDecimal(4);
        }

        var expected = FinanceLedgerService.Scale2(opening + await CashMovedAsync(tx, sessionId, account, ct));
        var delta = FinanceLedgerService.Scale2(expected - before);
        if (delta == 0m) return;

        // More cash expected: the surplus posted at the closing was this money, taken back
        await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
            AccountId: account,
            Direction: delta > 0m ? FinanceLedgerService.Debit : FinanceLedgerService.Credit,
            Amount: Math.Abs(delta),
            Kind: "cash_closing_adjustment",
            Description: "Venda offline depois do fechamento",
            CashSessionId: sessionId), ct);

        await using var upd = tx.CreateCommand("""
            update cash_session set closing_amount_expected = $1, difference = $2, late_cash = $3,
                   updated_at = $4, updated_by = $5
            where tenant_id = $6 and id = $7
            """);
        upd.Parameters.AddWithValue(expected);
        upd.Parameters.AddWithValue(FinanceLedgerService.Scale2(declared - expected));
        upd.Parameters.AddWithValue(FinanceLedgerService.Scale2(late + delta));
        upd.Parameters.AddWithValue(tx.Now);
        upd.Parameters.AddWithValue(tx.ActorId);
        upd.Parameters.AddWithValue(tx.TenantId);
        upd.Parameters.AddWithValue(sessionId);
        await upd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// The cash the session moved besides its opening (Go's sales.SummaryOf): the sales settled in
    /// it and their reversals, plus supplies, less withdrawals.
    /// </summary>
    private static async Task<decimal> CashMovedAsync(DbWriteTx tx, Guid sessionId, Guid account, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select coalesce(sum(case
                       when kind in ('settlement', 'reversal') and direction = 'credit' then amount
                       when kind in ('settlement', 'reversal') then -amount
                       when kind = 'cash_supply' then amount
                       when kind = 'cash_withdrawal' then -amount
                       else 0 end), 0)
            from financial_transaction
            where tenant_id = $1 and cash_session_id = $2 and account_id = $3 and kind <> 'cash_opening'
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(sessionId);
        cmd.Parameters.AddWithValue(account);
        return (decimal)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // As Go's decimal.String() in the message: without trailing zeros ("170", "175.1")
    private static string Plain(decimal d) => d.ToString("G29", CultureInfo.InvariantCulture);
}
