using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    public static decimal Scale(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Computes weighted average cost for an entry or preserves it for an exit (pure helper, unit-tested).
    /// </summary>
    public static (decimal NewQuantity, decimal NewAverageCost, decimal MovementUnitCost) ComputeMovement(
        decimal currentQty,
        decimal currentAvgCost,
        string direction,
        decimal moveQty,
        decimal? entryUnitCost)
    {
        var qty = Scale(moveQty, 4);
        if (direction == DirectionIn)
        {
            var unitCost = Scale(entryUnitCost ?? currentAvgCost, 4);
            decimal nextAvg;
            if (currentQty <= 0m)
            {
                nextAvg = unitCost;
            }
            else
            {
                var totalValue = (currentQty * currentAvgCost) + (qty * unitCost);
                nextAvg = Scale(totalValue / (currentQty + qty), 4);
            }
            return (Scale(currentQty + qty, 4), nextAvg, unitCost);
        }
        else
        {
            var unitCost = Scale(currentAvgCost, 4);
            return (Scale(currentQty - qty, 4), currentAvgCost, unitCost);
        }
    }

    // A supplier return removes the original receipt value. Ordinary exits retain the current average.
    private static decimal AverageAfterReturn(StockBalanceRow balance, decimal quantity, decimal unitCost, decimal remaining)
    {
        var residual = balance.Quantity * balance.AverageCost - quantity * unitCost;
        var average = remaining == 0 ? 0 : Scale(residual / remaining, 4);
        if (average < 0)
            throw ProblemException.Conflict("negative_valuation", "A devolução deixaria o estoque com custo negativo.");
        return average;
    }
}
