using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using static Decisao.Core.Api.Features.Fiscal.NfceContingency;

namespace Decisao.Core.Api.Features.Fiscal;

// Only the fixed XML profile written by the two terminals is accepted. No input XML is parsed,
// dereferenced or used to choose a transform. The certificate is pinned by the store's A1 import.
internal static class ContingencyXml
{
    private const string Ns = "http://www.portalfiscal.inf.br/nfe";
    private const string Ds = "http://www.w3.org/2000/09/xmldsig#";
    private const string Canonical = "http://www.w3.org/TR/2001/REC-xml-c14n-20010315";
    private const string Portal = "https://www.homologacao.nfce.fazenda.sp.gov.br/";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Layout(DateTimeOffset IssuedAt, int Number, string NumericCode,
        ContingencyAddress IssuerAddress, ContingencyPeriod? Contingency, string? SignedXml);

    private static Layout CentralLayout(NfceSnapshot snapshot) =>
        new(snapshot.IssuedAt.ToOffset(TimeSpan.FromHours(-3)), snapshot.Number,
            snapshot.NumericCode, snapshot.Request.Nfe.IssuerAddress, null, null);

    internal static string ReservedKey(NfceSnapshot snapshot) => AccessKey(CentralLayout(snapshot), snapshot.Issuer);

    internal static byte[] Central(NfceSnapshot snapshot)
    {
        var layout = CentralLayout(snapshot);
        var key = AccessKey(layout, snapshot.Issuer);
        var content = Content(layout, snapshot.Issuer, snapshot.Sale);
        return Encoding.UTF8.GetBytes($"<NFe xmlns=\"{Ns}\"><infNFe versao=\"4.00\" Id=\"NFe{key}\">{content}</infNFe>" +
            $"<infNFeSupl><qrCode>{Portal}qrcode?p={key}|3|2</qrCode><urlChave>{Portal}consulta</urlChave></infNFeSupl></NFe>");
    }

    internal static byte[] Verify(ContingencyInput note, TerminalIssuer issuer, ContingencySale sale)
    {
        var xml = note.SignedXml;
        var layout = new Layout(note.IssuedAt, note.Number, note.NumericCode, note.IssuerAddress, note.Contingency, xml);
        var key = AccessKey(layout, issuer);
        var id = "NFe" + key;
        var qr = key + "|3|2|" + note.IssuedAt.ToString("dd", Inv) + "|" + Money(sale.Total) +
            (sale.Cpf.Length == 0 ? "||" : "|2|" + sale.Cpf);
        var der = Extract(xml, "<X509Certificate>", "</X509Certificate>", 32768);
        var signature = Extract(xml, "<SignatureValue>", "</SignatureValue>", 2048);
        var qrSignature = Extract(xml, "<qrCode>" + Portal + "qrcode?p=" + qr + "|", "</qrCode>", 2048);
        var content = Content(layout, issuer, sale);
        var canonical = $"<infNFe xmlns=\"{Ns}\" Id=\"{id}\" versao=\"4.00\">{content}</infNFe>";
        // The SP65 wire contract fixes the XMLDSig and QR algorithms. The archive digest uses SHA-256.
        var hash = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(canonical)));
        string SignedInfo(bool expand)
        {
            string Algorithm(string name, string uri) =>
                $"<{name} Algorithm=\"{uri}\"" + (expand ? $"></{name}>" : " />");
            return Algorithm("CanonicalizationMethod", Canonical) + Algorithm("SignatureMethod", Ds + "rsa-sha1") +
                $"<Reference URI=\"#{id}\"><Transforms>" + Algorithm("Transform", Ds + "enveloped-signature") +
                Algorithm("Transform", Canonical) + "</Transforms>" + Algorithm("DigestMethod", Ds + "sha1") +
                $"<DigestValue>{hash}</DigestValue></Reference>";
        }
        var info = SignedInfo(false);
        var expected = $"<NFe xmlns=\"{Ns}\"><infNFe versao=\"4.00\" Id=\"{id}\">{content}</infNFe>" +
            $"<infNFeSupl><qrCode>{Portal}qrcode?p={qr}|{qrSignature}</qrCode><urlChave>{Portal}consulta</urlChave></infNFeSupl>" +
            $"<Signature xmlns=\"{Ds}\"><SignedInfo>{info}</SignedInfo><SignatureValue>{signature}</SignatureValue>" +
            $"<KeyInfo><X509Data><X509Certificate>{der}</X509Certificate></X509Data></KeyInfo></Signature></NFe>";
        if (xml != expected) throw Mismatch();
        var signed = $"<SignedInfo xmlns=\"{Ds}\">{SignedInfo(true)}</SignedInfo>";
        try
        {
            var bytes = Convert.FromBase64String(der);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != issuer.Fingerprint) throw Mismatch();
            using var cert = X509CertificateLoader.LoadCertificate(bytes);
            using var rsa = cert.GetRSAPublicKey();
            if (rsa is null || !Check(rsa, signed, signature) || !Check(rsa, qr, qrSignature)) throw Mismatch();
            return bytes;
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { throw Mismatch(); }
    }

    private static bool Check(RSA key, string text, string signature) =>
        key.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(signature),
            HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);

    private static string Extract(string xml, string start, string end, int limit)
    {
        var pos = xml.IndexOf(start, StringComparison.Ordinal);
        if (pos < 0) throw Mismatch();
        pos += start.Length;
        var length = xml.IndexOf(end, pos, StringComparison.Ordinal) - pos;
        if (length <= 0 || length > limit) throw Mismatch();
        var value = xml.Substring(pos, length);
        if (value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '='))) throw Mismatch();
        return value;
    }

    private static string AccessKey(Layout n, TerminalIssuer i)
    {
        var body = FormattableString.Invariant($"35{n.IssuedAt:yyMM}{i.Cnpj}65{i.Series:000}{n.Number:000000000}{(n.Contingency == null ? 1 : 9)}{n.NumericCode}");
        return WithCheckDigit(body);
    }

    internal static string WithCheckDigit(string body)
    {
        int sum = 0;
        for (int k = 0; k < body.Length; k++) sum += (body[^(k + 1)] - '0') * (2 + k % 8);
        return body + (sum % 11 < 2 ? 0 : 11 - sum % 11).ToString(Inv);
    }

    private static string Money(decimal value) => value.ToString("0.00", Inv);

    private static string E(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) throw Mismatch();
        var text = value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        return $"<{name}>{text}</{name}>";
    }

    private static string Content(Layout n, TerminalIssuer i, ContingencySale sale)
    {
        var a = n.IssuerAddress;
        const string format = "yyyy-MM-dd'T'HH:mm:sszzz";
        var ide = "<ide><cUF>35</cUF>" + E("cNF", n.NumericCode) + "<natOp>VENDA</natOp><mod>65</mod>" +
            E("serie", i.Series.ToString(Inv)) + E("nNF", n.Number.ToString(Inv)) + E("dhEmi", n.IssuedAt.ToString(format, Inv)) +
            "<tpNF>1</tpNF><idDest>1</idDest>" + E("cMunFG", i.Municipality) + "<tpImp>4</tpImp>" + E("tpEmis", n.Contingency == null ? "1" : "9") +
            E("cDV", AccessKey(n, i)[^1].ToString()) + "<tpAmb>2</tpAmb><finNFe>1</finNFe><indFinal>1</indFinal>" +
            "<indPres>1</indPres><procEmi>0</procEmi><verProc>Decisao-1</verProc>" +
            (n.Contingency == null ? "" : E("dhCont", n.Contingency.EnteredAt.ToOffset(n.IssuedAt.Offset).ToString(format, Inv)) +
            E("xJust", n.Contingency.Reason)) + "</ide>";
        var emit = "<emit>" + E("CNPJ", i.Cnpj) + E("xNome", i.LegalName) + "<enderEmit>" +
            E("xLgr", a.Name) + E("nro", a.Number) + E("xBairro", a.District) + E("cMun", i.Municipality) +
            E("xMun", a.City) + "<UF>SP</UF>" + E("CEP", a.Zip) + "<cPais>1058</cPais><xPais>BRASIL</xPais></enderEmit>" +
            E("IE", i.StateRegistration) + E("CRT", i.Regime == "mei" ? "4" : "1") + "</emit>";
        var dest = sale.Cpf.Length == 0 ? "" : "<dest>" + E("CPF", sale.Cpf) +
            "<xNome>NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL</xNome><indIEDest>9</indIEDest></dest>";
        var rows = new StringBuilder(ide + emit + dest);
        var discount = sale.Items.Sum(p => p.Discount);
        for (int index = 0; index < sale.Items.Length; index++) rows.Append(Item(sale.Items[index], index + 1));
        rows.Append("<total><ICMSTot>");
        foreach (var field in new[] { "vBC","vICMS","vICMSDeson","vFCP","vBCST","vST","vFCPST","vFCPSTRet",
            "vProd","vFrete","vSeg","vDesc","vII","vIPI","vIPIDevol","vPIS","vCOFINS","vOutro","vNF" })
            rows.Append(E(field, Money(field switch
            {
                "vProd" => sale.Total + discount, "vDesc" => discount, "vNF" => sale.Total, _ => 0m
            })));
        rows.Append("</ICMSTot></total><transp><modFrete>9</modFrete></transp><pag>");
        // Payment UUIDs are not ordered on the wire. Match each signed entry against the sale exactly once.
        var tenders = sale.Tenders.Select(Tender).ToList();
        if (n.SignedXml == null) rows.AppendJoin("", tenders);
        var offset = n.SignedXml?.IndexOf("<pag>", StringComparison.Ordinal) + 5 ?? 0;
        while (n.SignedXml != null && tenders.Count > 0)
        {
            var match = tenders.FindIndex(t => offset <= n.SignedXml.Length && n.SignedXml.AsSpan(offset).StartsWith(t, StringComparison.Ordinal));
            if (match < 0) throw Mismatch();
            rows.Append(tenders[match]);
            offset += tenders[match].Length;
            tenders.RemoveAt(match);
        }
        var change = sale.Tenders.Sum(t => t.Received) - sale.Total;
        if (change > 0) rows.Append(E("vTroco", Money(change)));
        return rows.Append("</pag>").ToString();
    }

    private static string Tender(ContingencyTender p) =>
        "<detPag>" + E("indPag", p.Deferred ? "1" : "0") + E("tPag", p.Code) + E("vPag", Money(p.Received)) +
        (p.Code is "03" or "04" ? "<card><tpIntegra>2</tpIntegra>" +
            (p.Brand == null ? "" : E("tBand", p.Brand)) + (p.Authorization == null ? "" : E("cAut", p.Authorization)) +
            "</card>" : "") + "</detPag>";

    private static string Item(TerminalProduct p, int index)
    {
        var price = p.Price.ToString("0.0000", Inv);
        var quantity = p.Quantity.ToString("0.0000", Inv);
        var barcode = p.Barcode ?? "SEM GTIN";
        var gross = Math.Round(p.Quantity * p.Price, 2, MidpointRounding.AwayFromZero);
        return "<det nItem=\"" + index.ToString(Inv) + "\"><prod>" + E("cProd", p.Sku) + E("cEAN", barcode) +
            E("xProd", index == 1 ? "NOTA FISCAL EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL" : p.Name) +
            E("NCM", p.Ncm) + (p.Cest == null ? "" : E("CEST", p.Cest)) + E("CFOP", p.Cfop) + E("uCom", p.Unit) +
            E("qCom", quantity) + E("vUnCom", price) + E("vProd", Money(gross)) + E("cEANTrib", barcode) +
            E("uTrib", p.Unit) + E("qTrib", quantity) + E("vUnTrib", price) +
            (p.Discount > 0 ? E("vDesc", Money(p.Discount)) : "") + "<indTot>1</indTot></prod><imposto>" +
            "<ICMS><ICMSSN102>" + E("orig", p.Origin.ToString(Inv)) + E("CSOSN", p.Csosn) + "</ICMSSN102></ICMS>" +
            "<PIS><PISNT>" + E("CST", p.Pis) + "</PISNT></PIS><COFINS><COFINSNT>" +
            E("CST", p.Cofins) + "</COFINSNT></COFINS></imposto></det>";
    }
}
