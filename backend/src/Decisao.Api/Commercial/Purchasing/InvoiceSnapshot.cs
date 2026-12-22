using System.Xml.Linq;
using Decisao.Nfce;

namespace Decisao.Api.Commercial;

internal sealed record ImportedInvoice(string Recipient, string State, string Registration, Street Address, ImportedItem[] Items);
internal sealed record ImportedItem(int Number, string Unit, string Ncm, string? Cest, string Cfop, int Origin,
    string Csosn, string Pis, string Cofins);

internal sealed partial class PurchasingService
{
    // Keep only the fields understood by the local return writer. An incomplete import
    // can still be received commercially, but must never supply invented tax defaults.
    /// <summary>Captures supplier invoice data for later review independently of the source file.</summary>
    private static string? CaptureInvoice(XElement info,XElement emit,XElement[] details,string recipient)
    {
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        // Locates a child within the expected invoice namespace.
        XElement? Child(XElement? parent,string name) =>
            parent?.Elements(ns+name).Take(2).ToArray() is [var one] ? one : null;
        // Reads a field from the captured invoice structure.
        string Field(XElement? parent,string name) => Child(parent,name)?.Value.Trim() ?? "";
        var ide = Child(info,"ide");
        var address = Child(emit,"enderEmit");
        var ie = Field(emit,"IE");
        if (Field(ide,"tpNF") != "1" || Field(ide,"finNFe") != "1" || Field(ide,"mod") != "55" ||
            Field(ide,"tpAmb") != "2" || address == null || ie.Length is < 2 or > 14 || !ie.All(char.IsAsciiDigit))
            return null;
        var street = new Street(Field(address,"xLgr"),Field(address,"nro"),Field(address,"xBairro"),
            Field(address,"xMun"),Field(address,"cMun"),Field(address,"CEP"));
        var items = new List<ImportedItem>();
        foreach (var det in details)
        {
            var prod = Child(det,"prod");
            var tax = Child(det,"imposto");
            var icms = Child(Child(tax,"ICMS"),"ICMSSN102");
            var pis = Child(Child(tax,"PIS"),"PISNT");
            var cofins = Child(Child(tax,"COFINS"),"COFINSNT");
            if (!int.TryParse((string?)det.Attribute("nItem"),out var number) || number is < 1 or > 990 ||
                prod == null || tax == null || tax.Elements().Count() != 3 ||
                new[] { "ICMS","PIS","COFINS" }.Any(k => Child(tax,k)?.Elements().Count() != 1) ||
                Field(icms,"orig") is not [>= '0' and <= '8'] ||
                prod.Elements().Any(x => x.Name.LocalName is "vFrete" or "vSeg" or "vOutro")) return null;
            items.Add(new(number,Field(prod,"uCom"),Field(prod,"NCM"),(string?)Child(prod,"CEST"),
                Field(prod,"CFOP"),Field(icms,"orig")[0]-'0',Field(icms,"CSOSN"),Field(pis,"CST"),Field(cofins,"CST")));
        }
        return Serialize(new ImportedInvoice(recipient,Field(address,"UF"),ie,street,items.ToArray()));
    }
}
