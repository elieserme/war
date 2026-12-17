using System.Text.Json;
using System.Xml.Linq;
using Decisao.Api.Commercial;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Fiscal.NFe;

internal sealed record PaymentDetail(Guid PaymentId,string? PixType = null,int? Integration = null,
    string? AcquirerCnpj = null);
internal sealed record PaymentEntry(string Code,decimal Received,bool Deferred,int? Integration = null,
    string? Acquirer = null,string? Brand = null,string? Authorization = null);
internal sealed record Settlement(PaymentEntry[] Entries,decimal Change);

internal static class NfePayments
{
    public static Settlement? Capture(PaidLine[] lines,PaymentDetail[] details,decimal total,decimal change)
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

internal sealed partial class NfeWriter
{
    private static XElement Payments(JsonElement extra,decimal total)
    {
        // Before settlement snapshots, admission allowed exactly one cash payment without change.
        var settlement = extra.TryGetProperty("settlement",out var raw)
            ? raw.Deserialize<Settlement>(JsonSerializerOptions.Web)!
            : new Settlement([new PaymentEntry("01",total,false)],0);
        if (settlement.Entries.Sum(x => x.Received) - settlement.Change != total)
            throw new Unsupported("payments");
        var group = E("pag");
        foreach (var p in settlement.Entries)
        {
            var detail = E("detPag",E("indPag",p.Deferred ? 1 : 0),E("tPag",p.Code),E("vPag",Money(p.Received)));
            if (p.Integration.HasValue)
                detail.Add(E("card",E("tpIntegra",p.Integration.Value),p.Acquirer == null ? null : E("CNPJ",p.Acquirer),
                    p.Brand == null ? null : E("tBand",p.Brand),p.Authorization == null ? null : E("cAut",p.Authorization)));
            group.Add(detail);
        }
        if (settlement.Change > 0) group.Add(E("vTroco",Money(settlement.Change)));
        return group;
    }
}
