using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    /// <summary>
    /// Apportions an amount (e.g. freight + other costs or general discount) proportionally across items,
    /// assigning any rounding remainder cents to the last item.
    /// </summary>
    public static decimal[] Apportion(decimal amount, decimal[] totals, decimal[] quantities)
    {
        var shares = new decimal[totals.Length];
        if (totals.Length == 0 || amount == 0m) return shares;

        var totalWeight = totals.Sum();
        var weights = totalWeight > 0m ? totals : quantities;
        totalWeight = weights.Sum();
        if (totalWeight <= 0m) return shares;

        var allocated = 0m;
        for (var i = 0; i < weights.Length; i++)
        {
            if (i == weights.Length - 1)
                shares[i] = FinanceLedgerService.Scale2(amount - allocated);
            else
            {
                shares[i] = FinanceLedgerService.Scale2(amount * (weights[i] / totalWeight));
                allocated += shares[i];
            }
        }
        return shares;
    }

    private static void AllocateReceiptCosts(CrudRecord receipt)
    {
        var itemSpec = ReceiptSpec.Children[0];
        var extraCosts = receipt.GetDecimal("freightAmount") + receipt.GetDecimal("otherCosts");
        var itemTotals = receipt.Children[0].Select(r => (decimal)r.Get(itemSpec, "total")!).ToArray();
        var itemQtys = receipt.Children[0].Select(r => (decimal)r.Get(itemSpec, "quantity")!).ToArray();
        var apportioned = AllocateByMeasureOrValue(receipt, extraCosts, itemTotals, itemQtys);
        for (var i = 0; i < receipt.Children[0].Count; i++)
            receipt.Children[0][i].Set(itemSpec, "apportionedCosts", apportioned[i]);
    }

    // Measures represent the entire line. Cumulative rounding prevents a negative last
    // allocation on receipts with many small lines, and reconciles to the original cents.
    private static decimal[] AllocateByMeasureOrValue(CrudRecord receipt, decimal extra, decimal[] totals, decimal[] quantities)
    {
        var spec = ReceiptSpec.Children[0];
        var rows = receipt.Children[0];
        var weight = rows.Any(r => r.Get(spec, "weightKg") != null);
        var volume = rows.Any(r => r.Get(spec, "volumeLiters") != null);
        if (!weight && !volume) return Apportion(extra, totals, quantities);
        var key = weight ? "weightKg" : "volumeLiters";
        var measures = rows.Select(r => r.Get(spec, key) as decimal? ?? 0m).ToArray();
        if ((weight && volume) || measures.Any(n => n is <= 0 or > 99999999 || StockService.Scale(n, 4) != n))
            throw ProblemException.Invalid("items", "Informe apenas peso ou apenas volume positivo em todos os itens.");
        var sum = measures.Sum();
        decimal accumulated = 0, previous = 0;
        for (int i = 0; i < measures.Length; i++)
        {
            accumulated += measures[i];
            var current = FinanceLedgerService.Scale2(extra * (accumulated / sum));
            measures[i] = current - previous;
            previous = current;
        }
        return measures;
    }
}
