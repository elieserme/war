using System.Text.Json.Serialization;
using Decisao.Domain.Fiscal;

namespace Decisao.Domain.Tax;

public sealed class RuleVersion : EstablishmentRow
{
    public Guid Id { get; init; } = Ids.New();
    public required string Selector { get; init; }
    public DateOnly ValidFrom { get; init; }
    public DateOnly? ValidUntil { get; init; }
    public int Version { get; init; }
    public required string Policy { get; init; }
}

public sealed class CalculationItem : EstablishmentRow
{
    public Guid Id { get; init; }
    public Guid RuleId { get; init; }
    public Guid ProductId { get; init; }
    public DateOnly Competence { get; init; }
    public required string Request { get; init; }
    public required string Snapshot { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed record Scenario(string Regime, string State, string Destination, string Operation,
    string Recipient, string Classification, int? Origin, string? Cest, string? Municipality);
public sealed record Component(string Tax, string Code, [property: JsonRequired] decimal Rate, [property: JsonRequired] decimal Reduction, [property: JsonRequired] bool IncludeFreight,
    string? TaxClass = null, [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IncludeOther = null);
public sealed record ItemAmounts(decimal Quantity, [property: JsonRequired] decimal UnitPrice, decimal Discount, decimal Freight,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal Other = 0);
public sealed record Breakdown(string Tax, string Code, decimal Rate, decimal Deduction, decimal Basis,
    decimal Amount, string? TaxClass);

public static class TaxCalculator
{
    public const string Algorithm = "ad-valorem-v1";
    /// <summary>Rounds fiscal amounts to cents with midpoint values away from zero.</summary>
    private static decimal Round(decimal n) => decimal.Round(n,2,MidpointRounding.AwayFromZero);
    /// <summary>Computes the extended item price before deductions.</summary>
    public static decimal Gross(ItemAmounts a) => Round(a.Quantity * a.UnitPrice);

    /// <summary>Checks the item amounts before calculating a tax base.</summary>
    public static bool Valid(ItemAmounts a) =>
        a.Quantity is > 0 and <= 100000000 && a.UnitPrice is >= 0 and <= 100000000 &&
        a.Other is >= 0 and <= 100000000 && Round(a.Other) == a.Other && a.Discount >= 0 && a.Freight is >= 0 and <= 100000000 &&
        decimal.Round(a.Quantity,4) == a.Quantity && decimal.Round(a.UnitPrice,4) == a.UnitPrice &&
        Round(a.Discount) == a.Discount && Round(a.Freight) == a.Freight && a.Discount <= Gross(a);

    /// <summary>Computes the taxable base and amount for one rule component.</summary>
    public static Breakdown Evaluate(ItemAmounts a, Component c)
    {
        if (!Valid(a) || a.Other != 0 && c.IncludeOther == null || c.Rate is < 0 or > 100 || c.Reduction is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(a));
        var net = Gross(a) - a.Discount + (c.IncludeFreight ? a.Freight : 0) + (c.IncludeOther == true ? a.Other : 0);
        var deduction = Round(net * c.Reduction / 100);
        var basis = net - deduction;
        return new(c.Tax,c.Code,c.Rate,deduction,basis,Round(basis * c.Rate / 100),c.TaxClass);
    }
}
