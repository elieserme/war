using System.Text.Json;
using System.Xml.Linq;

namespace Decisao.Nfce;

internal sealed partial class NfeWriter
{
    /// <summary>Builds the item tax elements from the captured assessment.</summary>
    private static XElement Taxes(JsonElement tax,RetainedTax? retained,Reform reform)
    {
        var components = tax.GetProperty("components").EnumerateArray().ToDictionary(x => Text(x,"tax"));
        if (!components.TryGetValue("icms",out var icms) ||
            !components.ContainsKey("pis") || !components.ContainsKey("cofins") ||
            new[] { icms,components["pis"],components["cofins"] }.Any(c => Amount(c,"rate") != 0 ||
                Amount(c,"deduction") != 0 || Amount(c,"amount") != 0)) throw new Unsupported("tax_components");
        // Builds a contribution group for an individual tax component.
        XElement Contribution(string name)
        {
            var code = Text(components[name.ToLowerInvariant()],"code");
            if (code is not ("04" or "05" or "06" or "07" or "08" or "09")) throw new Unsupported(name);
            return E(name,E(name+"NT",E("CST",code)));
        }
        var code = Text(icms,"code");
        var origin = E("orig",tax.GetProperty("item").GetProperty("origin").GetInt32());
        var group = (code,retained) switch
        {
            ("102" or "103" or "300" or "400",null) => E("ICMSSN102",origin,E("CSOSN",code)),
            ("500",not null) => E("ICMSSN500",origin,E("CSOSN",code),E("vBCSTRet",Money(retained.Basis)),
                E("pST",retained.Rate.ToString("0.0000",Inv)),E("vICMSSubstituto",Money(retained.SubstituteAmount)),
                E("vICMSSTRet",Money(retained.RetainedAmount))),
            _ => throw new Unsupported("csosn_or_retained_tax")
        };
        return E("imposto",E("ICMS",group),Contribution("PIS"),Contribution("COFINS"),reform.Item(components));
    }

    /// <summary>Appends the captured product lines and their taxes to the invoice.</summary>
    private static void AddItems(XElement info,JsonElement snapshot,bool retail,Layout layout,bool interstate)
    {
        var returning = snapshot.TryGetProperty("referenceKey",out var reference);
        var index = 0;
        decimal gross = 0,discount = 0,freight = 0,other = 0;
        var reform = new Reform();
        var retained = (layout.Retained ?? []).ToDictionary(x => x.SaleItemId);
        foreach (var item in snapshot.GetProperty("items").EnumerateArray())
        {
            var sold = item.GetProperty("product");
            var tax = item.GetProperty("tax");
            var amounts = tax.GetProperty("input").GetProperty("amounts");
            var classification = tax.GetProperty("item");
            var price = Amount(amounts,"unitPrice");
            var quantity = Amount(amounts,"quantity");
            var value = Amount(tax,"gross");
            var reduction = Amount(amounts,"discount");
            var delivery = Amount(amounts,"freight");
            if (Amount(sold,"factor") != 1 || price <= 0 || value <= 0) throw new Unsupported("package_or_price");
            var extra = amounts.TryGetProperty("other",out var cost) ? cost.GetDecimal() : 0;
            other += extra;
            gross += value;
            discount += reduction;
            freight += delivery;
            var cfop = Text(tax.GetProperty("rule").GetProperty("policy"),"cfop");
            var inbound = returning && snapshot.GetProperty("saleReturnId").ValueKind == JsonValueKind.String;
            var prefix = inbound ? (interstate ? '2' : '1') : (interstate ? '6' : '5');
            if (cfop[0] != prefix) throw new Unsupported("cfop");
            var unit = Text(sold,"unit");
            var barcode = sold.GetProperty("barcode").GetString();
            if (string.IsNullOrWhiteSpace(barcode)) barcode = "SEM GTIN";
            var description = retail && index == 0
                ? "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL" : Text(sold,"name");
            var product = E("prod",E("cProd",Text(sold,"sku")),E("cEAN",barcode),E("xProd",description),
                E("NCM",Text(classification,"ncm")),classification.GetProperty("cest").GetString() is string cest ? E("CEST",cest) : null,
                E("CFOP",cfop),E("uCom",unit),E("qCom",quantity.ToString("0.0000",Inv)),E("vUnCom",price.ToString("0.0000",Inv)),
                E("vProd",Money(value)),E("cEANTrib",barcode),E("uTrib",unit),E("qTrib",quantity.ToString("0.0000",Inv)),
                E("vUnTrib",price.ToString("0.0000",Inv)),delivery > 0 ? E("vFrete",Money(delivery)) : null,
                reduction > 0 ? E("vDesc",Money(reduction)) : null,extra > 0 ? E("vOutro",Money(extra)) : null,E("indTot",1));
            RetainedTax? st = null;
            if (retained.Count > 0) retained.Remove(item.GetProperty("id").GetGuid(),out st);
            var taxes = Taxes(tax,st,reform);
            info.Add(E("det",new XAttribute("nItem",++index),product,taxes,
                taxes.Element(Ns+"IBSCBS") != null ? E("vItem",Money(value-reduction+delivery+extra)) : null,
                returning ? E("DFeReferenciado",E("chaveAcesso",reference.GetString()),
                    E("nItem",item.GetProperty("originalItem").GetInt32())) : null));
        }
        var total = Amount(snapshot,"total");
        if (retained.Count != 0 || reform.Count > 0 && reform.Count != index) throw new Unsupported("tax_components");
        if (index == 0 || total != gross - discount + freight + other || total <= 0) throw new Unsupported("totals");
        var totals = E("ICMSTot");
        foreach (var field in new[] { "vBC","vICMS","vICMSDeson","vFCP","vBCST","vST","vFCPST","vFCPSTRet",
            "vProd","vFrete","vSeg","vDesc","vII","vIPI","vIPIDevol","vPIS","vCOFINS","vOutro","vNF" })
            totals.Add(E(field,Money(field switch { "vProd" => gross,"vFrete" => freight,"vDesc" => discount,"vOutro" => other,"vNF" => total,_ => 0m })));
        var summary = E("total",totals);
        if (reform.Count > 0) summary.Add(reform.Total(),E("vNFTot",Money(total)));
        info.Add(summary,E("transp",E("modFrete",layout.FreightMode ?? 9)),
            returning ? E("pag",E("detPag",E("tPag","90"),E("vPag","0.00"))) : Payments(snapshot.GetProperty("nfe"),total));
    }
}
