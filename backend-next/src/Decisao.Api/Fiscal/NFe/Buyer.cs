using System.Text.Json.Serialization;
using Decisao.Api.Common.Validation;
using Decisao.Domain.Commercial;

namespace Decisao.Api.Fiscal.NFe;

internal sealed record RetainedTax(Guid SaleItemId, [property:JsonRequired] decimal Basis,
    [property:JsonRequired] decimal Rate,[property:JsonRequired] decimal SubstituteAmount,
    [property:JsonRequired] decimal RetainedAmount)
{
    internal bool Valid() => Basis > 0 && Rate is > 0 and <= 100 && SubstituteAmount >= 0 && RetainedAmount >= 0 &&
        decimal.Round(Rate,4) == Rate && decimal.Round(Basis,2) == Basis &&
        decimal.Round(SubstituteAmount,2) == SubstituteAmount && decimal.Round(RetainedAmount,2) == RetainedAmount;
}

internal sealed record Buyer(string State,int Indicator,bool Final,string? Registration)
{
    internal static Buyer? Capture(DocumentInput input,Sale sale,string origin)
    {
        var layout = input.Nfe!;
        var retail = input.Model == "65";
        var interstate = input.Destination != origin;
        var doc = sale.CustomerDocument;
        var company = doc != null && Cnpj.IsValid(doc);
        var cpf = doc != null && Cnpj.IsValidCpf(doc);
        if (!company && !cpf && !(retail && string.IsNullOrEmpty(doc) && layout.CustomerAddress == null)) return null;
        if (retail && (company || interstate || input.Recipient != "consumer" || sale.FreightAmount != 0 ||
            sale.OtherAmount != 0 || layout.FreightMode is not (null or 9))) return null;
        if (!retail && layout.CustomerAddress == null) return null;
        if (layout.FreightMode is not (null or 0 or 1 or 2 or 3 or 4 or 9) ||
            (sale.FreightAmount != 0 || interstate) && layout.FreightMode is null or 9) return null;
        var ie = layout.StateRegistration?.Trim();
        var indicator = input.Recipient switch
        {
            "taxpayer" when ie is { Length: >= 2 and <= 14 } && ie.All(char.IsAsciiDigit) => 1,
            "exempt" when ie == null => 2,
            "consumer" when ie == null && layout.FinalConsumer != false => 9,
            _ => 0
        };
        if (indicator == 0 || indicator != 9 && layout.FinalConsumer == null) return null;
        return new(input.Destination,indicator,layout.FinalConsumer ?? true,ie);
    }
}
