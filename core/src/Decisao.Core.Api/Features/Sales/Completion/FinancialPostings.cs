using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task PostSalePaymentsAsync(DbWriteTx tx, CallerContext caller, CrudRecord order,
        SalePayments payments, SaleCashSession session, Guid? revenueCategory, Guid? feeCategory, CancellationToken ct)
    {
        var (sessionId, sessionAccountId, sessionClosed) = session;
        var id = order.Id!.Value;
        var storeId = order.GetGuid("storeId")!.Value;
        var orderTotal = payments.Total;
        var paySpec = OrderSpec.Children[1];
        var issueDate = order.Get("issueDate") as DateOnly? ?? TodayLocal();
        var today = TodayLocal();
        var code = order.GetString("code") ?? id.ToString();
        var lateCashAdded = 0m;

        TitleCreateRequest Receivable(Guid categoryId, string description, decimal amount,
            (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] installments) =>
            new(Kind: "receivable", PartnerId: order.GetGuid("customerId"), Description: description,
                CategoryId: categoryId, StoreId: storeId, IssueDate: issueDate, TotalAmount: amount,
                SourceType: "sales_order", SourceId: id, DocumentNumber: code, Installments: installments);

        if (order.Children[1].Count == 0 && orderTotal > 0m && revenueCategory.HasValue)
        {
            var schedule = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, order.GetGuid("paymentTermId"), issueDate, orderTotal, ct);
            await FinanceLedgerService.CreateTitleAsync(tx, Receivable(revenueCategory.Value, $"Venda {code}", orderTotal, schedule), ct);
        }

        for (var i = 0; i < order.Children[1].Count; i++)
        {
            var pay = order.Children[1][i];
            var meta = payments.Methods[i];
            var amount = (decimal)pay.Get(paySpec, "amount")!;
            var installmentCount = (short)(pay.Get(paySpec, "installments") ?? (short)1);
            var firstDue = pay.Get(paySpec, "firstDueDate") as DateOnly? ?? today.AddDays(30);
            var description = $"Venda {code} ({meta.Name})";

            if (meta.GeneratesReceivable)
            {
                if (revenueCategory.HasValue)
                {
                    var installments = (order.GetGuid("paymentTermId") is { } ptId && installmentCount == 1)
                        ? await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, ptId, issueDate, amount, ct)
                        : FinanceLedgerService.SplitEqualInstallments(firstDue, installmentCount, amount, meta.Id);
                    await FinanceLedgerService.CreateTitleAsync(tx, Receivable(revenueCategory.Value, description, amount, installments), ct);
                }
            }
            else
            {
                var useSession = meta.Kind == "cash" && sessionId.HasValue && sessionAccountId.HasValue;
                var accountId = useSession
                    ? sessionAccountId!.Value
                    : meta.FinancialAccountId ?? throw ProblemException.Invalid($"payments[{i}].paymentMethodId", $"{meta.Name} não tem conta financeira: informe-a na forma de pagamento.");

                // Each payment has its own installment and ledger entry. Round its fee once for both.
                var feeAmount = meta.FeePercent > 0m ? FinanceLedgerService.Scale2(amount * (meta.FeePercent / 100m)) : 0m;
                Guid? installmentId = null;
                if (revenueCategory.HasValue)
                {
                    var due = today.AddDays(Math.Max(meta.DaysToSettle, 0));
                    var schedule = new (DateOnly DueDate, decimal Amount, Guid? PaymentMethodId)[] { (due, amount, meta.Id) };
                    installmentId = await FinanceLedgerService.CreatePaidTitleAsync(tx,
                        Receivable(revenueCategory.Value, description, amount, schedule), caller, today, feeAmount, ct);
                }

                if (useSession && sessionClosed)
                {
                    lateCashAdded += amount;
                }
                else
                {
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: accountId,
                        Direction: FinanceLedgerService.Credit,
                        Amount: amount,
                        Kind: "settlement",
                        Description: description,
                        TransactionDate: today,
                        CategoryId: revenueCategory,
                        PartnerId: order.GetGuid("customerId"),
                        InstallmentId: installmentId,
                        CashSessionId: useSession ? sessionId : null,
                        PrincipalAmount: amount), ct);
                }

                if (feeAmount > 0m)
                {
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: accountId,
                        Direction: FinanceLedgerService.Debit,
                        Amount: feeAmount,
                        Kind: "fee",
                        Description: $"Taxa {meta.Name} — Venda {code}",
                        TransactionDate: today,
                        CategoryId: feeCategory,
                        PartnerId: order.GetGuid("customerId"),
                        InstallmentId: installmentId), ct);
                }
            }
        }

        if (lateCashAdded > 0m && sessionId.HasValue)
            await ApplyLateCashAsync(tx, caller, sessionId.Value, lateCashAdded, ct);
    }
}
