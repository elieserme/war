using System.Text.Json;
using System.Xml.Linq;

namespace Decisao.Api.Fiscal.NFe;

internal sealed partial class NfeWriter
{
    private static XElement Taxes(JsonElement tax)
    {
        var components = tax.GetProperty("components").EnumerateArray().ToDictionary(x => Text(x,"tax"));
        if (components.Count != 3 || !components.TryGetValue("icms",out var icms) ||
            !components.ContainsKey("pis") || !components.ContainsKey("cofins") ||
            Text(icms,"code") != "102" || components.Values.Any(c => Amount(c,"rate") != 0 ||
                Amount(c,"deduction") != 0 || Amount(c,"amount") != 0)) throw new Unsupported("tax_components");
        XElement Contribution(string name)
        {
            var code = Text(components[name.ToLowerInvariant()],"code");
            if (code is not ("04" or "05" or "06" or "07" or "08" or "09")) throw new Unsupported(name);
            return E(name,E(name+"NT",E("CST",code)));
        }
        return E("imposto",E("ICMS",E("ICMSSN102",E("orig",tax.GetProperty("item").GetProperty("origin").GetInt32()),
            E("CSOSN","102"))),Contribution("PIS"),Contribution("COFINS"));
    }

    private static void AddItems(XElement info,JsonElement snapshot,bool retail)
    {
        var index = 0;
        decimal gross = 0,discount = 0,freight = 0;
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
            gross += value;
            discount += reduction;
            freight += delivery;
            var cfop = Text(tax.GetProperty("rule").GetProperty("policy"),"cfop");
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
                reduction > 0 ? E("vDesc",Money(reduction)) : null,E("indTot",1));
            info.Add(E("det",new XAttribute("nItem",++index),product,Taxes(tax)));
        }
        var total = Amount(snapshot,"total");
        if (index == 0 || total != gross - discount + freight || total <= 0) throw new Unsupported("totals");
        var totals = E("ICMSTot");
        foreach (var field in new[] { "vBC","vICMS","vICMSDeson","vFCP","vBCST","vST","vFCPST","vFCPSTRet",
            "vProd","vFrete","vSeg","vDesc","vII","vIPI","vIPIDevol","vPIS","vCOFINS","vOutro","vNF" })
            totals.Add(E(field,Money(field switch { "vProd" => gross,"vFrete" => freight,"vDesc" => discount,"vNF" => total,_ => 0m })));
        info.Add(E("total",totals),E("transp",E("modFrete",9)),
            E("pag",E("detPag",E("tPag","01"),E("vPag",Money(total)))));
    }
}
