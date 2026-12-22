using Decisao.Api.Common.Validation;
using Decisao.Api.Commercial;
using Decisao.Domain.Commercial;

using Decisao.Nfce;

namespace Decisao.Api.Fiscal;

internal static class NfeBuyer
{
    /// <summary>Captures buyer and delivery information compatible with the selected invoice model.</summary>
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

internal static class NfePayments
{
    /// <summary>Reconciles saved sale tenders with electronic details, change and any reviewed deferred balance.</summary>
    public static Settlement? Capture(PaidLine[] lines,PaymentDetail[] details,decimal total,decimal change,bool allowDeferred)
    {
        if (lines.Length is 0 or > 100 || details.Length > lines.Length || details.Any(d => d == null) ||
            details.DistinctBy(d => d.PaymentId).Count() != details.Length || lines.Sum(l => l.Payment.Amount) != total)
            return null;
        var pending = details.ToDictionary(d => d.PaymentId);
        var entries = new List<PaymentEntry>();
        foreach (var line in lines)
        {
            var tender = line.Payment;
            var received = tender.ReceivedAmount ?? tender.Amount;
            if (received <= 0 || received < tender.Amount || decimal.Round(received,2) != received) return null;
            if (line.Kind == "cash")
            {
                entries.Add(new("01",received,false));
                continue;
            }
            if (RetailPayment.DeferredCode(line.Kind) is { } deferred)
            {
                if (!allowDeferred || tender.Schedule is not { Length: > 0 } schedule ||
                    schedule.Length != tender.Installments || schedule.Sum(x => x.Amount) != tender.Amount ||
                    received != tender.Amount || tender.CardBrand != null || tender.AuthorizationCode != null ||
                    tender.PixTxid != null) return null;
                entries.Add(new(deferred,tender.Amount,true));
                continue;
            }
            if (received != tender.Amount || !pending.Remove(line.Id,out var detail)) return null;
            var code = (line.Kind,detail.PixType) switch
            {
                ("pix","static") => "20", ("pix","dynamic") => "17",
                ("credit_card",null) => "03", ("debit_card",null) => "04", _ => null
            };
            if (code == null || tender.Installments > 1 && code != "03") return null;
            if (code == "20")
            {
                if (detail.Integration != null || detail.AcquirerCnpj != null) return null;
                entries.Add(new(code,received,false));
                continue;
            }
            if (detail.Integration is not (1 or 2) || detail.AcquirerCnpj != null && !Cnpj.IsValid(detail.AcquirerCnpj))
                return null;
            var authorization = tender.AuthorizationCode;
            if (detail.Integration == 1 && (detail.AcquirerCnpj == null || string.IsNullOrWhiteSpace(authorization)))
                return null;
            var brand = code == "17" ? null : tender.CardBrand;
            if (brand != null && (brand.Length != 2 || !brand.All(char.IsAsciiDigit)) ||
                authorization is { Length: > 128 }) return null;
            entries.Add(new(code,received,tender.Installments > 1,detail.Integration,detail.AcquirerCnpj,brand,authorization));
        }
        return pending.Count == 0 && entries.Sum(x => x.Received) - change == total && change >= 0
            ? new(entries.ToArray(),change) : null;
    }
}

