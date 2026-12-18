using System.Text.Json;
using System.Xml.Linq;

namespace Decisao.Nfce;

internal sealed record PaymentDetail(Guid PaymentId,string? PixType = null,int? Integration = null,
    string? AcquirerCnpj = null);
internal sealed record PaymentEntry(string Code,decimal Received,bool Deferred,int? Integration = null,
    string? Acquirer = null,string? Brand = null,string? Authorization = null);
internal sealed record Settlement(PaymentEntry[] Entries,decimal Change);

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
