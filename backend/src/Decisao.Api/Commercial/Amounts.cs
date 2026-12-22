namespace Decisao.Api.Commercial;

internal abstract partial class CommercialService
{
    /// <summary>Rounds to cents using midpoint-to-even and formats the wire value.</summary>
    protected static string Money(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven)
        .ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Rounds an amount to monetary precision.</summary>
    protected static decimal Cents(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    // Round cumulative shares so even a large number of small items conserves the exact total.
    /// <summary>Distributes an amount across lines while preserving the total in cents.</summary>
    protected static decimal[] Shares(decimal amount, decimal[] weights)
    {
        var sum = weights.Sum();
        if (sum == 0 && amount > 0) throw Invalid("total");
        decimal prior = 0, cumulative = 0;
        return weights.Select(weight =>
        {
            cumulative += weight;
            var target = cumulative == sum ? amount : Cents(amount * cumulative / sum);
            var share = target - prior;
            prior = target;
            return share;
        }).ToArray();
    }
}
