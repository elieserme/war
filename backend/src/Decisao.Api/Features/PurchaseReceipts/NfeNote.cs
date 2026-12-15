using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;

namespace Decisao.Api.Features.PurchaseReceipts;

/// <summary>An item (det) of the NF-e</summary>
public sealed class NfeDet
{
    public string Number = "", Code = "", Ean = "", Description = "", Ncm = "", Cest = "", Cfop = "", Unit = "", Quantity = "",
        Value = "", EanTrib = "", Discount = "";

    /// <summary>The lots of the item (grupo rastro): number, quantity, manufacturing and expiration</summary>
    public List<NfeLot> Lots = [];

    /// <summary>The barcode of the item: the GTIN of the commercial unit, or of the taxed one</summary>
    public string? Gtin() => new[] { Ean, EanTrib }.Select(c => c.Trim()).FirstOrDefault(c => c.Length > 0 && Cnpj.IsValidGtin(c));
}

/// <summary>A lot of an item of the NF-e (rastro): nLote, qLote, dFab, dVal</summary>
public sealed record NfeLot(string Number, string Quantity, string Manufacturing, string Expiration);

/// <summary>The issuer (emit) or the recipient (dest) of the NF-e</summary>
public sealed class NfeParty
{
    public string Cnpj = "", Cpf = "", Name = "", TradeName = "", Ie = "";
    public string Street = "", Number = "", Complement = "", District = "", CityCode = "", City = "", State = "", ZipCode = "", Phone = "";

    public string Document() => Cnpj.Length > 0 ? Cnpj.Trim().ToUpperInvariant() : Cpf.Trim();
}

/// <summary>
/// An NF-e read from its XML (an nfeProc, or the NFe alone), as purchases/nfe.go of the Go API:
/// the elements by their local names, the declared encoding ignored (the NF-e is UTF-8)
/// </summary>
public sealed partial class NfeNote
{
    public string Id = "", Number = "", Series = "", IssuedAt = "", IssueDate = "";
    public string ProductsTotal = "", Freight = "", DiscountTotal = "", Total = "";
    public NfeParty Emit = new(), Dest = new();
    public List<NfeDet> Det = [];
    public string? ProtocolStatus;
    public string Key = "";

    [GeneratedRegex("^[0-9]{44}$")]
    private static partial Regex KeyDigits();

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex Ncm();

    [GeneratedRegex("^[0-9]{7}$")]
    private static partial Regex Cest();

    /// <summary>A key of 44 digits with its check digit (mod 11)</summary>
    public static bool ValidKey(string key)
    {
        if (!KeyDigits().IsMatch(key))
        {
            return false;
        }
        int sum = 0, weight = 2;
        for (var i = 42; i >= 0; i--)
        {
            sum += (key[i] - '0') * weight;
            if (++weight > 9)
            {
                weight = 2;
            }
        }
        var digit = 11 - sum % 11;
        return key[43] - '0' == (digit >= 10 ? 0 : digit);
    }

    private static ProblemException Invalid(string detail) => Problem.Invalid("xml", detail).ToException();

    /// <summary>The last child of the element with the local name (as a field of encoding/xml)</summary>
    private static XElement? Child(XElement? e, string name) => e?.Elements().LastOrDefault(x => x.Name.LocalName == name);

    private static string Text(XElement? e, params string[] path)
    {
        foreach (var name in path)
        {
            e = Child(e, name);
        }
        return e is null ? "" : string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value));
    }

    private static NfeParty Party(XElement? e) => new()
    {
        Cnpj = Text(e, "CNPJ"), Cpf = Text(e, "CPF"), Name = Text(e, "xNome"), TradeName = Text(e, "xFant"), Ie = Text(e, "IE"),
        Street = Text(e, "enderEmit", "xLgr"), Number = Text(e, "enderEmit", "nro"), Complement = Text(e, "enderEmit", "xCpl"),
        District = Text(e, "enderEmit", "xBairro"), CityCode = Text(e, "enderEmit", "cMun"), City = Text(e, "enderEmit", "xMun"),
        State = Text(e, "enderEmit", "UF"), ZipCode = Text(e, "enderEmit", "CEP"), Phone = Text(e, "enderEmit", "fone"),
    };

    /// <summary>Reads the NF-e of the XML; 422 on the field xml when it is not an authorized NF-e with items</summary>
    public static NfeNote Read(string xml)
    {
        var settings = new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = true, IgnoreProcessingInstructions = true,
        };
        XElement? inf = null, prot = null;
        try
        {
            // A declaration of encoding is of no use in a text already read
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('﻿')), settings);
            reader.Read();
            while (!reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName is not ("infNFe" or "infProt"))
                {
                    reader.Read();
                    continue;
                }
                var name = reader.LocalName;
                var element = (XElement)XNode.ReadFrom(reader);
                if (name == "infProt")
                {
                    prot = element;
                }
                else if (inf is not null)
                {
                    throw Invalid("O XML tem mais de uma NF-e.");
                }
                else
                {
                    inf = element;
                }
            }
        }
        catch (XmlException)
        {
            throw Invalid("O arquivo não é um XML válido.");
        }
        if (inf is null)
        {
            throw Invalid("O XML não é de uma NF-e.");
        }
        var n = new NfeNote
        {
            Id = inf.Attributes().LastOrDefault(a => a.Name.LocalName == "Id")?.Value ?? "",
            Number = Text(inf, "ide", "nNF"), Series = Text(inf, "ide", "serie"), IssuedAt = Text(inf, "ide", "dhEmi"),
            IssueDate = Text(inf, "ide", "dEmi"), Emit = Party(Child(inf, "emit")), Dest = Party(Child(inf, "dest")),
            ProductsTotal = Text(inf, "total", "ICMSTot", "vProd"), Freight = Text(inf, "total", "ICMSTot", "vFrete"),
            DiscountTotal = Text(inf, "total", "ICMSTot", "vDesc"), Total = Text(inf, "total", "ICMSTot", "vNF"),
            ProtocolStatus = prot is null ? null : Text(prot, "cStat"),
        };
        foreach (var det in inf.Elements().Where(x => x.Name.LocalName == "det"))
        {
            var prod = Child(det, "prod");
            n.Det.Add(new NfeDet
            {
                Number = det.Attributes().LastOrDefault(a => a.Name.LocalName == "nItem")?.Value ?? "",
                Code = Text(prod, "cProd"), Ean = Text(prod, "cEAN"), Description = Text(prod, "xProd"), Ncm = Text(prod, "NCM"),
                Cest = Text(prod, "CEST"), Cfop = Text(prod, "CFOP"), Unit = Text(prod, "uCom"), Quantity = Text(prod, "qCom"),
                Value = Text(prod, "vProd"), EanTrib = Text(prod, "cEANTrib"), Discount = Text(prod, "vDesc"),
                Lots = prod?.Elements().Where(x => x.Name.LocalName == "rastro")
                    .Select(r => new NfeLot(Text(r, "nLote"), Text(r, "qLote"), Text(r, "dFab"), Text(r, "dVal"))).ToList() ?? [],
            });
        }
        var id = n.Id.Trim();
        n.Key = id.StartsWith("NFe", StringComparison.Ordinal) ? id[3..] : id;
        if (!ValidKey(n.Key))
        {
            throw Invalid("A chave de acesso da NF-e é inválida.");
        }
        if (n.ProtocolStatus is { Length: > 0 } status && status is not ("100" or "150"))
        {
            throw Invalid($"A NF-e não está autorizada (situação {status} na SEFAZ).");
        }
        if (n.Det.Count == 0)
        {
            throw Invalid("A NF-e não tem itens.");
        }
        if (n.Det.Count > 500)
        {
            throw Invalid("A NF-e tem mais de 500 itens.");
        }
        if (n.Emit.Document().Length == 0)
        {
            throw Invalid("A NF-e não tem o documento do emitente.");
        }
        return n;
    }

    // ---- the values

    /// <summary>A decimal of the XML; 0 when it is not one</summary>
    public static decimal Amount(string text) =>
        decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var d) ? d : 0m;

    public static decimal Round(decimal d, int places) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    public static string Fixed(decimal d, int places) => Round(d, places).ToString("F" + places, CultureInfo.InvariantCulture);

    /// <summary>The text trimmed, at most n characters</summary>
    public static string Limit(string text, int n)
    {
        text = text.Trim();
        var runes = text.EnumerateRunes().ToList();
        return runes.Count <= n ? text : string.Concat(runes.Take(n).Select(r => r.ToString()));
    }

    public static string? Optional(string text) => text.Trim() is { Length: > 0 } t ? t : null;

    public static string? NcmOf(string text) => Ncm().IsMatch(text.Trim()) ? text.Trim() : null;

    public static string? CestOf(string text) => Cest().IsMatch(text.Trim()) ? text.Trim() : null;

    /// <summary>The cost of a unit for the quantity: the value of the item / quantity</summary>
    public static decimal UnitCost(decimal value, decimal quantity) => quantity > 0 ? Round(value / quantity, 4) : 0m;

    public static string PersonType(string document) => document.Length == 11 ? "individual" : "company";

    /// <summary>The date of issue (YYYY-MM-DD) of the note</summary>
    public string? IssueDay() => new[] { IssuedAt, IssueDate }.Where(t => t.Length >= 10).Select(t => t[..10])
        .FirstOrDefault(t => DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    /// <summary>
    /// The freight and the other costs of the note: what its total has beyond the products less
    /// the discounts (IPI, ST, insurance, other expenses)
    /// </summary>
    public (decimal Freight, decimal Other) Costs()
    {
        var freight = Amount(Freight);
        var other = Amount(Total) - Amount(ProductsTotal) + Amount(DiscountTotal) - freight;
        return (Round(freight, 2), Round(Math.Max(other, 0m), 2));
    }
}
