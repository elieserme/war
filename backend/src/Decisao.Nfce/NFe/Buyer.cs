using System.Text.Json.Serialization;

namespace Decisao.Nfce;

internal sealed record RetainedTax(Guid SaleItemId, [property:JsonRequired] decimal Basis,
    [property:JsonRequired] decimal Rate,[property:JsonRequired] decimal SubstituteAmount,
    [property:JsonRequired] decimal RetainedAmount)
{
    /// <summary>Checks retained tax amounts, rate bounds and decimal precision before XML generation.</summary>
    internal bool Valid() => Basis > 0 && Rate is > 0 and <= 100 && SubstituteAmount >= 0 && RetainedAmount >= 0 &&
        decimal.Round(Rate,4) == Rate && decimal.Round(Basis,2) == Basis &&
        decimal.Round(SubstituteAmount,2) == SubstituteAmount && decimal.Round(RetainedAmount,2) == RetainedAmount;
}

internal sealed record Buyer(string State,int Indicator,bool Final,string? Registration);
