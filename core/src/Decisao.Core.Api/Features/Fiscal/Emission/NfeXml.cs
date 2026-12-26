using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace Decisao.Core.Api.Features.Fiscal;

public static class NfeXml
{
    public static (string AccessKey, string EnviNfeXml) BuildEnvelope(NfeBuildContext ctx)
    {
        var ufCode = IbgeStateCode.ForEmission(ctx.EmitterState);
        // The envelope and the reserved access key must share a single numeric code (cNF).
        var cnf = RandomNumberGenerator.GetInt32(10_000_000, 99_999_999);
        // AAMM and dhEmi must agree even when UTC has already crossed a month boundary.
        var issuedAt = ctx.IssuedAt.ToOffset(TimeSpan.FromHours(-3));
        var accessKey = NfeAccessKey.Generate(ufCode, issuedAt, ctx.EmitterCnpj, ctx.Model, ctx.Series, ctx.Number, 1, cnf);
        var dv = accessKey[^1] - '0';
        var tpAmb = ctx.Production ? "1" : "2";
        var idDest = !string.IsNullOrWhiteSpace(ctx.CustomerState) &&
                     !string.Equals(ctx.CustomerState, ctx.EmitterState, StringComparison.OrdinalIgnoreCase) &&
                     ctx.Model == 55
            ? "2"
            : "1";
        var defaultCfop = idDest == "2" ? ctx.CfopInterstate : ctx.CfopInternal;
        var crt = ctx.TaxRegime is "mei" or "simples_nacional" ? "1" : ctx.TaxRegime == "simples_excesso" ? "2" : "3";

        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        var detElements = new List<XElement>(ctx.Items.Count);
        decimal vProdTotal = 0m;
        decimal vDescTotal = 0m;

        for (var i = 0; i < ctx.Items.Count; i++)
        {
            var item = ctx.Items[i];
            var vProd = Math.Round(item.Quantity * item.UnitPrice, 2, MidpointRounding.AwayFromZero);
            var vDesc = Math.Round(item.DiscountAmount, 2, MidpointRounding.AwayFromZero);
            vProdTotal += vProd;
            vDescTotal += vDesc;

            var ncm = string.IsNullOrWhiteSpace(item.Ncm) ? "00000000" : item.Ncm.PadLeft(8, '0')[..8];
            var cfop = string.IsNullOrWhiteSpace(item.Cfop) ? defaultCfop : item.Cfop;
            var prodEl = new XElement(ns + "prod",
                new XElement(ns + "cProd", string.IsNullOrWhiteSpace(item.Sku) ? (i + 1).ToString(CultureInfo.InvariantCulture) : item.Sku),
                new XElement(ns + "cEAN", "SEM GTIN"),
                new XElement(ns + "xProd", ctx.Production ? item.Description : "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"),
                new XElement(ns + "NCM", ncm),
                new XElement(ns + "CFOP", cfop),
                new XElement(ns + "uCom", string.IsNullOrWhiteSpace(item.Unit) ? "UN" : item.Unit),
                new XElement(ns + "qCom", item.Quantity.ToString("0.0000", CultureInfo.InvariantCulture)),
                new XElement(ns + "vUnCom", item.UnitPrice.ToString("0.0000", CultureInfo.InvariantCulture)),
                new XElement(ns + "vProd", vProd.ToString("0.00", CultureInfo.InvariantCulture)),
                new XElement(ns + "cEANTrib", "SEM GTIN"),
                new XElement(ns + "uTrib", string.IsNullOrWhiteSpace(item.Unit) ? "UN" : item.Unit),
                new XElement(ns + "qTrib", item.Quantity.ToString("0.0000", CultureInfo.InvariantCulture)),
                new XElement(ns + "vUnTrib", item.UnitPrice.ToString("0.0000", CultureInfo.InvariantCulture)),
                vDesc > 0 ? new XElement(ns + "vDesc", vDesc.ToString("0.00", CultureInfo.InvariantCulture)) : null,
                new XElement(ns + "indTot", "1"));

            var icmsNode = crt == "1"
                ? new XElement(ns + "ICMS", new XElement(ns + "ICMSSN102",
                    new XElement(ns + "orig", item.Origin.ToString(CultureInfo.InvariantCulture)),
                    new XElement(ns + "CSOSN", string.IsNullOrWhiteSpace(item.CstCsosn) ? "102" : item.CstCsosn)))
                : new XElement(ns + "ICMS", new XElement(ns + "ICMS00",
                    new XElement(ns + "orig", item.Origin.ToString(CultureInfo.InvariantCulture)),
                    new XElement(ns + "CST", "00"),
                    new XElement(ns + "modBC", "3"),
                    new XElement(ns + "vBC", "0.00"),
                    new XElement(ns + "pICMS", "0.00"),
                    new XElement(ns + "vICMS", "0.00")));

            detElements.Add(new XElement(ns + "det",
                new XAttribute("nItem", i + 1),
                prodEl,
                new XElement(ns + "imposto",
                    icmsNode,
                    new XElement(ns + "PIS", new XElement(ns + "PISNT", new XElement(ns + "CST", "07"))),
                    new XElement(ns + "COFINS", new XElement(ns + "COFINSNT", new XElement(ns + "CST", "07"))))));
        }

        var vNf = Math.Max(0m, Math.Round(ctx.TotalAmount > 0 ? ctx.TotalAmount : vProdTotal - vDescTotal, 2, MidpointRounding.AwayFromZero));
        var dhEmi = issuedAt.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

        XElement? destEl = null;
        var customerDoc = new string((ctx.CustomerDocument ?? string.Empty).Where(char.IsDigit).ToArray());
        if (!string.IsNullOrEmpty(customerDoc) || ctx.Model == 55)
        {
            var docEl = customerDoc.Length == 14
                ? new XElement(ns + "CNPJ", customerDoc)
                : new XElement(ns + "CPF", customerDoc.PadLeft(11, '0')[..11]);
            destEl = new XElement(ns + "dest",
                docEl,
                new XElement(ns + "xNome", ctx.Production ? (ctx.CustomerName ?? "CONSUMIDOR") : "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"),
                new XElement(ns + "indIEDest", "9"));
        }

        var infNFe = new XElement(ns + "infNFe",
            new XAttribute("versao", "4.00"),
            new XAttribute("Id", $"NFe{accessKey}"),
            new XElement(ns + "ide",
                new XElement(ns + "cUF", ufCode.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "cNF", cnf.ToString("D8", CultureInfo.InvariantCulture)),
                new XElement(ns + "natOp", ctx.OperationNature),
                new XElement(ns + "mod", ctx.Model.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "serie", ctx.Series.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "nNF", ctx.Number.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "dhEmi", dhEmi),
                new XElement(ns + "tpNF", "1"),
                new XElement(ns + "idDest", idDest),
                new XElement(ns + "cMunFG", string.IsNullOrWhiteSpace(ctx.EmitterCityIbge) ? "3550308" : ctx.EmitterCityIbge),
                new XElement(ns + "tpImp", ctx.Model == 65 ? "4" : "1"),
                new XElement(ns + "tpEmis", "1"),
                new XElement(ns + "cDV", dv.ToString(CultureInfo.InvariantCulture)),
                new XElement(ns + "tpAmb", tpAmb),
                new XElement(ns + "finNFe", "1"),
                new XElement(ns + "indFinal", "1"),
                new XElement(ns + "indPres", "1"),
                new XElement(ns + "procEmi", "0"),
                new XElement(ns + "verProc", "decisao-core-aot-1.0")),
            new XElement(ns + "emit",
                new XElement(ns + "CNPJ", new string(ctx.EmitterCnpj.Where(char.IsDigit).ToArray()).PadLeft(14, '0')[..14]),
                new XElement(ns + "xNome", ctx.EmitterLegalName),
                new XElement(ns + "enderEmit",
                    new XElement(ns + "xLgr", string.IsNullOrWhiteSpace(ctx.EmitterStreet) ? "Nao informado" : ctx.EmitterStreet),
                    new XElement(ns + "nro", string.IsNullOrWhiteSpace(ctx.EmitterNumber) ? "S/N" : ctx.EmitterNumber),
                    new XElement(ns + "xBairro", string.IsNullOrWhiteSpace(ctx.EmitterDistrict) ? "Centro" : ctx.EmitterDistrict),
                    new XElement(ns + "cMun", string.IsNullOrWhiteSpace(ctx.EmitterCityIbge) ? "3550308" : ctx.EmitterCityIbge),
                    new XElement(ns + "xMun", string.IsNullOrWhiteSpace(ctx.EmitterCity) ? "Sao Paulo" : ctx.EmitterCity),
                    new XElement(ns + "UF", string.IsNullOrWhiteSpace(ctx.EmitterState) ? "SP" : ctx.EmitterState),
                    new XElement(ns + "CEP", new string((ctx.EmitterZip ?? "01001000").Where(char.IsDigit).ToArray()).PadLeft(8, '0')[..8])),
                new XElement(ns + "IE", string.IsNullOrWhiteSpace(ctx.EmitterIe) ? "ISENTO" : ctx.EmitterIe),
                new XElement(ns + "CRT", crt)),
            destEl,
            detElements,
            new XElement(ns + "total",
                new XElement(ns + "ICMSTot",
                    new XElement(ns + "vBC", "0.00"),
                    new XElement(ns + "vICMS", "0.00"),
                    new XElement(ns + "vICMSDeson", "0.00"),
                    new XElement(ns + "vFCP", "0.00"),
                    new XElement(ns + "vBCST", "0.00"),
                    new XElement(ns + "vST", "0.00"),
                    new XElement(ns + "vFCPST", "0.00"),
                    new XElement(ns + "vFCPSTRet", "0.00"),
                    new XElement(ns + "vProd", vProdTotal.ToString("0.00", CultureInfo.InvariantCulture)),
                    new XElement(ns + "vFrete", "0.00"),
                    new XElement(ns + "vSeg", "0.00"),
                    new XElement(ns + "vDesc", vDescTotal.ToString("0.00", CultureInfo.InvariantCulture)),
                    new XElement(ns + "vII", "0.00"),
                    new XElement(ns + "vIPI", "0.00"),
                    new XElement(ns + "vIPIDevol", "0.00"),
                    new XElement(ns + "vPIS", "0.00"),
                    new XElement(ns + "vCOFINS", "0.00"),
                    new XElement(ns + "vOutro", "0.00"),
                    new XElement(ns + "vNF", vNf.ToString("0.00", CultureInfo.InvariantCulture)))),
            new XElement(ns + "transp", new XElement(ns + "modFrete", "9")),
            new XElement(ns + "pag",
                new XElement(ns + "detPag",
                    new XElement(ns + "tPag", "01"),
                    new XElement(ns + "vPag", vNf.ToString("0.00", CultureInfo.InvariantCulture)))),
            !string.IsNullOrWhiteSpace(ctx.AdditionalInfo)
                ? new XElement(ns + "infAdic", new XElement(ns + "infCpl", ctx.AdditionalInfo))
                : null);

        var enviNFe = new XElement(ns + "enviNFe",
            new XAttribute("versao", "4.00"),
            new XElement(ns + "idLote", "1"),
            new XElement(ns + "indSinc", "1"),
            new XElement(ns + "NFe", infNFe));

        return (accessKey, new XDocument(new XDeclaration("1.0", "utf-8", null), enviNFe).ToString(SaveOptions.DisableFormatting));
    }
}

public sealed record NfeItemBuildData(
    string? Sku,
    string Description,
    string? Ncm,
    string? Cfop,
    string? Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    short Origin,
    string? CstCsosn);

public sealed record NfeBuildContext(
    int Model,
    bool Production,
    int Series,
    int Number,
    DateTimeOffset IssuedAt,
    string OperationNature,
    string CfopInternal,
    string CfopInterstate,
    string TaxRegime,
    string EmitterCnpj,
    string EmitterLegalName,
    string? EmitterIe,
    string? EmitterStreet,
    string? EmitterNumber,
    string? EmitterDistrict,
    string? EmitterCity,
    string? EmitterCityIbge,
    string? EmitterState,
    string? EmitterZip,
    string? CustomerDocument,
    string? CustomerName,
    string? CustomerState,
    decimal TotalAmount,
    string? AdditionalInfo,
    IReadOnlyList<NfeItemBuildData> Items);
