using System.Xml;
using System.Xml.Linq;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    private static ParsedNfe ParseNfeDocument(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = 10_000_000
        };

        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF').Trim()), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw ProblemException.Invalid("xml", "O arquivo não é um XML válido.");
        }

        var infNodes = doc.Descendants().Where(e => e.Name.LocalName == "infNFe").ToList();
        if (infNodes.Count == 0)
            throw ProblemException.Invalid("xml", "O XML não é de uma NF-e.");
        if (infNodes.Count > 1)
            throw ProblemException.Invalid("xml", "O XML tem mais de uma NF-e.");

        var inf = infNodes[0];
        var prot = doc.Descendants().LastOrDefault(e => e.Name.LocalName == "infProt");

        var rawId = (inf.Attributes().LastOrDefault(a => a.Name.LocalName == "Id")?.Value ?? string.Empty).Trim();
        var key = rawId.StartsWith("NFe", StringComparison.Ordinal) ? rawId[3..] : rawId;
        if (!IsValidAccessKey(key))
            throw ProblemException.Invalid("xml", "A chave de acesso da NF-e é inválida.");

        var protStatus = prot is null ? null : ElemText(prot, "cStat").Trim();
        if (!string.IsNullOrEmpty(protStatus) && protStatus is not ("100" or "150"))
            throw ProblemException.Invalid("xml", $"A NF-e não está autorizada (situação {protStatus} na SEFAZ).");

        var emit = ReadParty(Child(inf, "emit"), "enderEmit");
        var dest = ReadParty(Child(inf, "dest"), "enderDest");
        if (emit.Document().Length == 0)
            throw ProblemException.Invalid("xml", "A NF-e não tem o documento do emitente.");

        var dets = new List<ParsedNfeDet>();
        foreach (var detEl in inf.Elements().Where(e => e.Name.LocalName == "det"))
        {
            var prod = Child(detEl, "prod");
            var lots = prod?.Elements()
                .Where(x => x.Name.LocalName == "rastro")
                .Select(r => new ParsedNfeLot(
                    ElemText(r, "nLote"),
                    ElemText(r, "qLote"),
                    ElemText(r, "dFab"),
                    ElemText(r, "dVal")))
                .ToList() ?? [];

            dets.Add(new ParsedNfeDet(
                Number: detEl.Attributes().LastOrDefault(a => a.Name.LocalName == "nItem")?.Value ?? string.Empty,
                Code: ElemText(prod, "cProd"),
                Ean: ElemText(prod, "cEAN"),
                EanTrib: ElemText(prod, "cEANTrib"),
                Description: ElemText(prod, "xProd"),
                Ncm: ElemText(prod, "NCM"),
                Cest: ElemText(prod, "CEST"),
                Cfop: ElemText(prod, "CFOP"),
                Unit: ElemText(prod, "uCom"),
                Quantity: ElemText(prod, "qCom"),
                Value: ElemText(prod, "vProd"),
                Discount: ElemText(prod, "vDesc"),
                Lots: lots));
        }

        if (dets.Count == 0)
            throw ProblemException.Invalid("xml", "A NF-e não tem itens.");
        if (dets.Count > 500)
            throw ProblemException.Invalid("xml", "A NF-e tem mais de 500 itens.");

        return new ParsedNfe(
            Key: key,
            Number: ElemText(inf, "ide", "nNF"),
            Series: ElemText(inf, "ide", "serie"),
            IssuedAt: ElemText(inf, "ide", "dhEmi"),
            IssueDate: ElemText(inf, "ide", "dEmi"),
            ProductsTotal: ElemText(inf, "total", "ICMSTot", "vProd"),
            Freight: ElemText(inf, "total", "ICMSTot", "vFrete"),
            DiscountTotal: ElemText(inf, "total", "ICMSTot", "vDesc"),
            Total: ElemText(inf, "total", "ICMSTot", "vNF"),
            Emit: emit,
            Dest: dest,
            Det: dets);
    }

    private static XElement? Child(XElement? e, string localName) =>
        e?.Elements().LastOrDefault(x => x.Name.LocalName == localName);

    private static string ElemText(XElement? e, params string[] path)
    {
        foreach (var seg in path)
            e = Child(e, seg);
        return e is null ? string.Empty : string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value));
    }

    private static ParsedNfeParty ReadParty(XElement? e, string addrElem) => new(
        Cnpj: ElemText(e, "CNPJ"),
        Cpf: ElemText(e, "CPF"),
        Name: ElemText(e, "xNome"),
        TradeName: ElemText(e, "xFant"),
        Ie: ElemText(e, "IE"),
        Street: ElemText(e, addrElem, "xLgr"),
        Number: ElemText(e, addrElem, "nro"),
        Complement: ElemText(e, addrElem, "xCpl"),
        District: ElemText(e, addrElem, "xBairro"),
        CityCode: ElemText(e, addrElem, "cMun"),
        City: ElemText(e, addrElem, "xMun"),
        State: ElemText(e, addrElem, "UF"),
        ZipCode: ElemText(e, addrElem, "CEP"),
        Phone: ElemText(e, addrElem, "fone"));

    private sealed record ParsedNfeLot(string Number, string Quantity, string Manufacturing, string Expiration);

    private sealed record ParsedNfeDet(
        string Number,
        string Code,
        string Ean,
        string EanTrib,
        string Description,
        string Ncm,
        string Cest,
        string Cfop,
        string Unit,
        string Quantity,
        string Value,
        string Discount,
        List<ParsedNfeLot> Lots)
    {
        public string? ValidGtin()
        {
            var e1 = Ean.Trim();
            if (e1.Length > 0 && DocumentValidator.IsValidGtin(e1)) return e1;
            var e2 = EanTrib.Trim();
            if (e2.Length > 0 && DocumentValidator.IsValidGtin(e2)) return e2;
            return null;
        }
    }

    private sealed record ParsedNfeParty(
        string Cnpj,
        string Cpf,
        string Name,
        string TradeName,
        string Ie,
        string Street,
        string Number,
        string Complement,
        string District,
        string CityCode,
        string City,
        string State,
        string ZipCode,
        string Phone)
    {
        public string Document() => Cnpj.Trim().Length > 0 ? Cnpj.Trim().ToUpperInvariant() : Cpf.Trim();
    }

    private sealed record ParsedNfe(
        string Key,
        string Number,
        string Series,
        string IssuedAt,
        string IssueDate,
        string ProductsTotal,
        string Freight,
        string DiscountTotal,
        string Total,
        ParsedNfeParty Emit,
        ParsedNfeParty Dest,
        List<ParsedNfeDet> Det)
    {
        public string? IssueDay() => ExtractDate(IssuedAt) ?? ExtractDate(IssueDate);

        public (decimal Freight, decimal Other) Costs()
        {
            var freight = ParseAmount(Freight);
            var other = ParseAmount(Total) - ParseAmount(ProductsTotal) + ParseAmount(DiscountTotal) - freight;
            return (Round(freight, 2), Round(Math.Max(other, 0m), 2));
        }
    }
}
