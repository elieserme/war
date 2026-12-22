namespace Decisao.Domain;

public sealed record AnnualSeatCharge(DateOnly CycleStart, DateOnly RenewalDate, DateOnly ActivationDate,
    int Quantity, decimal AnnualUnitPrice, int CycleDays, int RemainingDays, decimal Total)
{
    /// <summary>Prorates additional annual seats over the remaining subscription cycle.</summary>
    public static AnnualSeatCharge Calculate(DateOnly start, DateOnly renewal, DateOnly activation,
        int quantity, decimal annualUnitPrice)
    {
        if (start == default || start.Year == 9999 || renewal != start.AddYears(1))
            throw new ArgumentOutOfRangeException(nameof(renewal));
        if (activation < start || activation >= renewal)
            throw new ArgumentOutOfRangeException(nameof(activation));
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        if (annualUnitPrice <= 0 || annualUnitPrice > 9999999999999999.99m ||
            decimal.Round(annualUnitPrice, 2) != annualUnitPrice)
            throw new ArgumentOutOfRangeException(nameof(annualUnitPrice));

        // The renewal day belongs to the next cycle. Keep the daily rate unrounded.
        var days = renewal.DayNumber - start.DayNumber;
        var remaining = renewal.DayNumber - activation.DayNumber;
        var total = decimal.Round(annualUnitPrice * quantity * remaining / days, 2, MidpointRounding.AwayFromZero);
        if (total > 9999999999999999.99m) throw new ArgumentOutOfRangeException(nameof(quantity));
        return new(start, renewal, activation, quantity, annualUnitPrice, days, remaining, total);
    }
}
