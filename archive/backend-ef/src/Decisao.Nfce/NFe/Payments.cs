using System.Text.Json;
using System.Xml.Linq;

namespace Decisao.Nfce;

public sealed record PaymentDetail(Guid PaymentId,string? PixType = null,int? Integration = null,
    string? AcquirerCnpj = null);
// POS profile for payments confirmed externally by the operator.
public sealed record RetailPayment(Guid Id,string Kind,decimal Amount,decimal Received,int Installments)
{
    /// <summary>Maps supported non-card credit arrangements to their fiscal payment code.</summary>
    internal static string? DeferredCode(string kind) => kind switch
    {
        "store_credit" => "05",
        "bank_slip" => "15",
        _ => null
    };

    /// <summary>Validates one tender and derives its fiscal payment fields.</summary>
    internal PaymentEntry Entry()
    {
        if (!Decisao.Domain.Ids.IsV7(Id) || Amount <= 0 || Received < Amount ||
            decimal.Round(Amount,2) != Amount || decimal.Round(Received,2) != Received ||
            Kind != "cash" && Received != Amount || Installments < 1 ||
            Installments > 1 && Kind != "credit_card" && DeferredCode(Kind) == null || Amount * 100 < Installments)
            throw new InvalidOperationException("Confira os valores, parcelas e troco da NFC-e.");
        if (DeferredCode(Kind) is { } code) return new(code,Amount,true);
        return Kind switch
        {
            "cash" => new("01",Received,false),
            "pix" => new("20",Received,false),
            "credit_card" => new("03",Received,Installments > 1,2),
            "debit_card" => new("04",Received,false,2),
            _ => throw new InvalidOperationException("Forma de pagamento incompatível com a NFC-e.")
        };
    }

    /// <summary>Reconciles distinct terminal payments and cash change with the sale total.</summary>
    internal static Settlement Capture(RetailPayment[] lines,decimal total)
    {
        if (lines.Length is 0 or > 50 || lines.DistinctBy(x => x.Id).Count() != lines.Length ||
            lines.Sum(x => x.Amount) != total)
            throw new InvalidOperationException("Confira os pagamentos da NFC-e.");
        return new(lines.Select(x => x.Entry()).ToArray(),lines.Sum(x => x.Received) - total);
    }

    /// <summary>Returns only the electronic payment metadata required by the API.</summary>
    public static PaymentDetail[] Details(RetailPayment[] lines,decimal total)
    {
        var entries = Capture(lines,total).Entries;
        return lines.Select((line,i) => new PaymentDetail(line.Id,line.Kind == "pix" ? "static" : null,
            entries[i].Integration)).Where(x => x.PixType != null || x.Integration != null).ToArray();
    }
}

internal sealed record PaymentEntry(string Code,decimal Received,bool Deferred,int? Integration = null,
    string? Acquirer = null,string? Brand = null,string? Authorization = null);
internal sealed record Settlement(PaymentEntry[] Entries,decimal Change);

internal sealed partial class NfeWriter
{
    /// <summary>Renders the saved settlement and supports earlier cash-only snapshots.</summary>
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
