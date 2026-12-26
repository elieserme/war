using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private sealed record PaymentMethodMeta(
        Guid Id,
        string Name,
        string Kind,
        Guid? FinancialAccountId,
        decimal FeePercent,
        int DaysToSettle,
        short MaxInstallments,
        bool GeneratesReceivable,
        bool AllowsChange,
        bool Active);

    private readonly record struct SalePayments(PaymentMethodMeta[] Methods, decimal Total, decimal Change, bool HasCash);

    // Preserve input order even when several payments use the same method.
    private static SalePayments ValidateSalePayments(CrudRecord order, Dictionary<Guid, PaymentMethodMeta> methods)
    {
        var orderTotal = order.GetDecimal("total");
        var paySpec = OrderSpec.Children[1];
        var orderedMethods = new PaymentMethodMeta[order.Children[1].Count];
        var paidSum = 0m;
        var changeTotal = 0m;
        var hasCash = false;

        for (var i = 0; i < order.Children[1].Count; i++)
        {
            var pay = order.Children[1][i];
            var pmId = (Guid)pay.Get(paySpec, "paymentMethodId")!;
            var amt = (decimal)pay.Get(paySpec, "amount")!;
            var instCount = (short)(pay.Get(paySpec, "installments") ?? (short)1);
            var received = pay.Get(paySpec, "receivedAmount") as decimal?;

            if (!methods.TryGetValue(pmId, out var meta) || !meta.Active)
                throw ProblemException.Invalid($"payments[{i}].paymentMethodId", "Forma de pagamento não encontrada ou inativa.");
            if (instCount > meta.MaxInstallments)
                throw ProblemException.Invalid($"payments[{i}].installments", $"{meta.Name} aceita até {meta.MaxInstallments} parcelas.");
            if (meta.GeneratesReceivable && order.GetGuid("customerId") is null)
                throw ProblemException.Invalid("customerId", $"{meta.Name} exige o cliente.");
            if (received.HasValue)
            {
                if (!meta.AllowsChange)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", $"{meta.Name} não dá troco.");
                if (received.Value < amt)
                    throw ProblemException.Invalid($"payments[{i}].receivedAmount", "O valor recebido é menor que o pagamento.");
                changeTotal += FinanceLedgerService.Scale2(received.Value - amt);
            }
            if (meta.Kind == "cash") hasCash = true;
            paidSum += amt;
            orderedMethods[i] = meta;
        }

        paidSum = FinanceLedgerService.Scale2(paidSum);
        if (orderTotal > 0m && order.Children[1].Count == 0 && order.GetGuid("paymentTermId") is null)
            throw ProblemException.Invalid("payments", "Informe os pagamentos da venda.");
        if (order.Children[1].Count > 0 && paidSum != orderTotal)
            throw ProblemException.Invalid("payments", $"A soma dos pagamentos ({paidSum:F2}) deve ser igual ao total ({orderTotal:F2}).");

        return new SalePayments(orderedMethods, orderTotal, changeTotal, hasCash);
    }
}
