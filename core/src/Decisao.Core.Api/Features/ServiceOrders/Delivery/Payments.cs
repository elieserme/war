using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task PostDeliveryPaymentsAsync(DbWriteTx tx, CallerContext caller, CrudRecord updated,
        Guid? paymentTermId, List<ParsedDeliverPayment> payments, CancellationToken ct)
    {
        var id = updated.Id!.Value;
        var total = updated.GetDecimal("total");
        var code = updated.GetString("code") ?? id.ToString();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var categoryCode = updated.GetDecimal("subtotalServices") >= updated.GetDecimal("subtotalProducts") ? "1.02" : "1.01";

        if (payments.Count == 0)
        {
            if (total <= 0m) return;
            var effectiveTerm = paymentTermId ?? updated.GetGuid("paymentTermId");
            if (!effectiveTerm.HasValue || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, caller.CompanyId, RegistersEndpoints.PaymentTermSpec, effectiveTerm.Value, ct))
                throw ProblemException.Invalid("payments", "Informe os pagamentos ou a condição de pagamento.");
            var revenue = await FinanceLedgerService.FindSystemCategoryAsync(tx, categoryCode, ct);
            if (revenue.HasValue)
            {
                var insts = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, effectiveTerm.Value, today, total, ct);
                await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                    Kind: "receivable",
                    PartnerId: updated.GetGuid("customerId"),
                    Description: $"OS {code}",
                    CategoryId: revenue.Value,
                    StoreId: updated.GetGuid("storeId"),
                    IssueDate: today,
                    TotalAmount: total,
                    SourceType: "service_order",
                    SourceId: id,
                    DocumentNumber: code,
                    Installments: insts), ct);
            }
            return;
        }

        var sum = FinanceLedgerService.Scale2(payments.Sum(p => p.Amount));
        if (sum != total)
            throw ProblemException.Invalid("payments", $"A soma dos pagamentos ({sum:F2}) deve ser igual ao total ({total:F2}).");

        var (methods, activeCashSessionId, activeCashAccountId, categoryId, feeCategoryId) =
            await LoadDeliveryPaymentsAsync(tx, caller, updated.GetGuid("storeId")!.Value, categoryCode, payments, ct);

        for (var i = 0; i < payments.Count; i++)
        {
            var p = payments[i];
            if (!methods.TryGetValue(p.PaymentMethodId, out var method) || !method.Active)
                throw ProblemException.Invalid($"payments[{i}].paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            if (p.Installments > method.MaxInstallments)
                throw ProblemException.Invalid($"payments[{i}].installments", $"{method.Name} aceita até {method.MaxInstallments} parcelas.");
            if (p.ReceivedAmount.HasValue)
            {
                if (!method.AllowsChange)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", $"{method.Name} não dá troco.");
                if (p.ReceivedAmount.Value < p.Amount)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", "O valor recebido é menor que o pagamento.");
            }

            await SaveDeliveryPaymentAsync(tx, caller, id, p, ct);
            if (!categoryId.HasValue) continue;
            var desc = $"OS {code} ({method.Name})";

            if (method.GeneratesReceivable)
            {
                var insts = FinanceLedgerService.SplitEqualInstallments(p.FirstDueDate ?? today.AddDays(30), p.Installments, p.Amount, p.PaymentMethodId);
                await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
                    Kind: "receivable",
                    PartnerId: updated.GetGuid("customerId"),
                    Description: desc,
                    CategoryId: categoryId.Value,
                    StoreId: updated.GetGuid("storeId"),
                    IssueDate: today,
                    TotalAmount: p.Amount,
                    SourceType: "service_order",
                    SourceId: id,
                    DocumentNumber: code,
                    Installments: insts), ct);
            }
            else
            {
                var accountId = method.Kind == "cash" && activeCashAccountId.HasValue
                    ? activeCashAccountId.Value
                    : method.AccountId ?? throw ProblemException.Invalid($"payments[{i}].paymentMethodId", $"{method.Name} não tem conta financeira: informe-a na forma de pagamento.");

                var due = today.AddDays(Math.Max(method.DaysToSettle, 0));
                var feeAmt = method.FeePercent > 0m ? FinanceLedgerService.Scale2(p.Amount * (method.FeePercent / 100m)) : 0m;
                var instId = await FinanceLedgerService.CreatePaidTitleAsync(tx, new TitleCreateRequest(
                    Kind: "receivable",
                    PartnerId: updated.GetGuid("customerId"),
                    Description: desc,
                    CategoryId: categoryId.Value,
                    StoreId: updated.GetGuid("storeId"),
                    IssueDate: today,
                    TotalAmount: p.Amount,
                    SourceType: "service_order",
                    SourceId: id,
                    DocumentNumber: code,
                    Installments: [(due, p.Amount, p.PaymentMethodId)]), caller, today, feeAmt, ct);

                await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                    AccountId: accountId,
                    Direction: FinanceLedgerService.Credit,
                    Amount: p.Amount,
                    Kind: "settlement",
                    Description: desc,
                    TransactionDate: today,
                    CategoryId: categoryId,
                    PartnerId: updated.GetGuid("customerId"),
                    InstallmentId: instId,
                    CashSessionId: method.Kind == "cash" ? activeCashSessionId : null,
                    PrincipalAmount: p.Amount), ct);

                if (feeAmt > 0m)
                {
                    await FinanceLedgerService.PostTransactionAsync(tx, new FinancePosting(
                        AccountId: accountId,
                        Direction: FinanceLedgerService.Debit,
                        Amount: feeAmt,
                        Kind: "fee",
                        Description: $"Taxa {method.Name} — OS {code}",
                        TransactionDate: today,
                        CategoryId: feeCategoryId,
                        PartnerId: updated.GetGuid("customerId"),
                        InstallmentId: instId), ct);
                }
            }
        }
    }

    private static async Task SaveDeliveryPaymentAsync(DbWriteTx tx, CallerContext caller, Guid id,
        ParsedDeliverPayment p, CancellationToken ct)
    {
        await tx.Sql("""
            insert into service_order_payment (
                company_uuid, id, service_order_id, created_at, created_by,
                payment_method_id, amount, installments, received_amount,
                authorization_code, card_brand, pix_txid, first_due_date, notes)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
            """).ExecuteAsync([
            caller.CompanyId,
            Guid.CreateVersion7(),
            id,
            tx.Now,
            caller.UserId,
            p.PaymentMethodId,
            p.Amount,
            p.Installments,
            p.ReceivedAmount,
            p.AuthorizationCode,
            p.CardBrand,
            p.PixTxid,
            p.FirstDueDate,
            p.Notes
        ], ct);
    }
}
