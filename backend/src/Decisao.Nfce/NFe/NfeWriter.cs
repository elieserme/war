using System.Text.Json.Serialization;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Decisao.Api.Common.Validation;
using Decisao.Domain.Fiscal;

namespace Decisao.Nfce;

public sealed record Street(string Name,string Number,string District,string City,string Municipality,string Zip);
internal sealed record Layout(Street IssuerAddress,Street? CustomerAddress = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaymentDetail[]? Payments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StateRegistration = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FinalConsumer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FreightMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RetainedTax[]? Retained = null);
/// <summary>Identifies the field that the supported fiscal layout cannot represent.</summary>
internal sealed class Unsupported(string field) : Exception(field);
internal interface INfeWriter
{
    /// <summary>Renders the captured document using the supplied certificate and signing key.</summary>
    string Write(LocalDocument document,X509Certificate2 certificate,RSA key);
}

internal sealed partial class NfeWriter : INfeWriter
{
    private static readonly XNamespace Ns = "http://www.portalfiscal.inf.br/nfe";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    /// <summary>Creates an element in the NF-e namespace.</summary>
    private static XElement E(string name,params object?[] content) => new(Ns+name,content);
    /// <summary>Formats fiscal money with an invariant decimal point and two digits.</summary>
    private static string Money(decimal value) => value.ToString("0.00",Inv);
    /// <summary>Reads a required text field from the saved snapshot.</summary>
    private static string Text(JsonElement node,string field) => node.GetProperty(field).GetString() ?? throw new Unsupported(field);
    /// <summary>Reads a decimal amount from the saved snapshot.</summary>
    private static decimal Amount(JsonElement node,string field) => node.GetProperty(field).GetDecimal();
    /// <summary>Completes the access key with its check digit.</summary>
    private static string AccessKey(string prefix)
    {
        if (prefix.Length != 43 || !prefix.All(char.IsAsciiDigit)) throw new Unsupported("access_key");
        var sum = 0;
        for (var i = 0;i < prefix.Length;i++) sum += (prefix[42-i]-'0') * (2 + i%8);
        var digit = 11 - sum%11;
        return prefix + (digit >= 10 ? "0" : digit.ToString(Inv));
    }

    /// <summary>Builds the named address group for the specified state.</summary>
    private static XElement Address(string name,Street? address,string state)
    {
        if (address == null || !Regions.Matches(state,address.Municipality) ||
            address.Zip == null || !Cnpj.IsValidZipCode(address.Zip)) throw new Unsupported(name);
        return E(name,E("xLgr",address.Name),E("nro",address.Number),E("xBairro",address.District),
            E("cMun",address.Municipality),E("xMun",address.City),E("UF",state),E("CEP",address.Zip),
            E("cPais","1058"),E("xPais","BRASIL"));
    }

    /// <summary>Builds the recipient group when required by the buyer and invoice model.</summary>
    private static XElement? Recipient(JsonElement snapshot,Layout layout,bool retail,Buyer buyer)
    {
        var doc = snapshot.GetProperty("customerDocument").GetString();
        if (string.IsNullOrEmpty(doc) && retail && layout.CustomerAddress == null) return null;
        if (doc == null || !(Cnpj.IsValidCpf(doc) || !retail && Cnpj.IsValid(doc))) throw new Unsupported("customerDocument");
        return E("dest",E(doc.Length == 11 ? "CPF" : "CNPJ",doc),E("xNome","NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL"),
            retail && layout.CustomerAddress == null ? null : Address("enderDest",layout.CustomerAddress,buyer.State),
            E("indIEDest",buyer.Indicator),buyer.Registration == null ? null : E("IE",buyer.Registration));
    }

    /// <summary>Assembles the invoice from the persisted snapshot and fiscal layout.</summary>
    private static XElement Build(LocalDocument d,RSA key)
    {
        var s = JsonSerializer.Deserialize<JsonElement>(d.Snapshot);
        var issuer = s.GetProperty("issuer");
        var extra = s.GetProperty("nfe");
        var layout = extra.GetProperty("layout").Deserialize<Layout>(JsonSerializerOptions.Web)!;
        var retail = d.Model == "65";
        var municipality = Text(issuer,"municipality");
        var state = Text(issuer,"state");
        var code = Regions.Code(state);
        var buyer = extra.TryGetProperty("buyer",out var b) ? b.Deserialize<Buyer>(JsonSerializerOptions.Web)!
            : new Buyer(state,9,true,null);
        if (layout.IssuerAddress?.Municipality != municipality || !Regions.Matches(state,municipality))
            throw new Unsupported("issuerAddress");
        var cnpj = Text(issuer,"cnpj");
        var series = s.GetProperty("series").GetInt32();
        var number = s.GetProperty("number").GetInt32();
        var date = TimeZoneInfo.ConvertTime(new DateTimeOffset(d.CreatedAt),Regions.Zone(state,municipality));
        if (DateOnly.FromDateTime(date.DateTime) != s.GetProperty("issueDate").Deserialize<DateOnly>()) throw new Unsupported("issueDate");
        var cnf = Text(extra,"numericCode");
        var offline = extra.TryGetProperty("contingency",out var detail) && detail.ValueKind == JsonValueKind.Object
            ? detail.Deserialize<Contingency>(JsonSerializerOptions.Web) : null;
        if (offline != null && (!retail || state != "SP" || !offline.Valid(date))) throw new Unsupported("contingency");
        var mode = offline == null ? 1 : 9;
        var access = AccessKey(FormattableString.Invariant($"{code}{date:yyMM}{cnpj}{d.Model}{series:000}{number:000000000}{mode}{cnf}"));
        var returning = d.Category == "return";
        var inbound = returning && s.GetProperty("saleReturnId").ValueKind == JsonValueKind.String;
        var operation = returning ? (inbound ? "DEVOLUCAO DE VENDA" : "DEVOLUCAO DE COMPRA") : "VENDA";
        var ide = E("ide",E("cUF",code),E("cNF",cnf),E("natOp",operation),E("mod",d.Model),E("serie",series),
            E("nNF",number),E("dhEmi",date.ToString("yyyy-MM-dd'T'HH:mm:sszzz",Inv)),E("tpNF",inbound ? 0 : 1),
            E("idDest",buyer.State == state ? 1 : 2),E("cMunFG",municipality),E("tpImp",retail ? 4 : 1),E("tpEmis",mode),E("cDV",access[^1].ToString()),
            E("tpAmb",2),E("finNFe",returning ? 4 : 1),E("indFinal",buyer.Final ? 1 : 0),E("indPres",returning ? 0 : 1),E("procEmi",0),E("verProc","Decisao-1"));
        if (offline != null)
            ide.Add(E("dhCont",offline.EnteredAt.ToOffset(date.Offset).ToString("yyyy-MM-dd'T'HH:mm:sszzz",Inv)),
                E("xJust",offline.Reason));
        var emit = E("emit",E("CNPJ",cnpj),E("xNome",Text(extra,"legalName")),Address("enderEmit",layout.IssuerAddress,state),
            E("IE",Text(issuer,"stateRegistration")),E("CRT",Text(issuer,"regime") switch {
                "mei" => 4, "simples_nacional" => 1, _ => throw new Unsupported("regime") }));
        var info = E("infNFe",new XAttribute("versao","4.00"),new XAttribute("Id","NFe"+access),
            ide,emit,Recipient(s,layout,retail,buyer));
        AddItems(info,s,retail,layout,buyer.State != state);
        var root = E("NFe",info);
        if (retail)
        {
            var portal = Regions.Homologation(state);
            var data = access+"|3|2";
            if (offline != null)
            {
                var cpf = s.GetProperty("customerDocument").GetString();
                data += "|"+date.ToString("dd",Inv)+"|"+Money(Amount(s,"total"))+"|"+(string.IsNullOrEmpty(cpf) ? "|" : "2|"+cpf);
                var signature = key.SignData(System.Text.Encoding.UTF8.GetBytes(data),HashAlgorithmName.SHA1,RSASignaturePadding.Pkcs1);
                data += "|"+Convert.ToBase64String(signature);
            }
            root.Add(E("infNFeSupl",E("qrCode",portal.Qr+"?p="+data),E("urlChave",portal.Lookup)));
        }
        return root;
    }

    /// <summary>Builds and signs the document with the issuer's certificate.</summary>
    public string Write(LocalDocument document,X509Certificate2 certificate,RSA key)
    {
        var output = SignElement(Build(document,key),certificate,key);
        NfeSchemas.Validate(output);
        return output;
    }

    /// <summary>Creates the signed request for an unused numbering interval.</summary>
    internal static string Invalidate(string cnpj,int year,int series,int first,int last,string reason,
        X509Certificate2 certificate,RSA key)
    {
        var yy = (year % 100).ToString("D2",Inv);
        var id = FormattableString.Invariant($"ID35{yy}{cnpj}65{series:D3}{first:D9}{last:D9}");
        var info = E("infInut",new XAttribute("Id",id),E("tpAmb","2"),E("xServ","INUTILIZAR"),
            E("cUF","35"),E("ano",yy),E("CNPJ",cnpj),E("mod","65"),E("serie",series),
            E("nNFIni",first),E("nNFFin",last),E("xJust",reason));
        var output = SignElement(E("inutNFe",new XAttribute("versao","4.00"),info),certificate,key);
        NfeSchemas.ValidateInvalidation(output);
        return output;
    }

    /// <summary>Creates the cancellation event bound to the original protocol.</summary>
    internal static string Cancel(string access,string protocol,string reason,DateTimeOffset now,
        X509Certificate2 certificate,RSA key)
    {
        var detail = E("detEvento",new XAttribute("versao","1.00"),E("descEvento","Cancelamento"),
            E("nProt",protocol),E("xJust",reason));
        var info = E("infEvento",new XAttribute("Id","ID110111"+access+"01"),E("cOrgao","35"),
            E("tpAmb","2"),E("CNPJ",access.Substring(6,14)),E("chNFe",access),
            E("dhEvento",now.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM-dd'T'HH:mm:sszzz",Inv)),
            E("tpEvento","110111"),E("nSeqEvento",1),E("verEvento","1.00"),detail);
        var signed = SignElement(E("evento",new XAttribute("versao","1.00"),info),certificate,key);
        var envelope = $"""<envEvento xmlns="{Ns}" versao="1.00"><idLote>{access.Substring(25,9)}</idLote>{signed}</envEvento>""";
        NfeSchemas.ValidateCancellation(envelope,detail.ToString(SaveOptions.DisableFormatting));
        return envelope;
    }

    /// <summary>Creates a correction event with the supplied sequence number.</summary>
    internal static string Correct(string access,int sequence,string text,DateTimeOffset now,
        X509Certificate2 certificate,RSA key)
    {
        var detail = E("detEvento",new XAttribute("versao","1.00"),E("descEvento","Carta de Correcao"),
            E("xCorrecao",text),E("xCondUso",NfeSchemas.Conditions));
        var info = E("infEvento",new XAttribute("Id","ID110110"+access+sequence.ToString("00",Inv)),
            E("cOrgao","35"),E("tpAmb","2"),E("CNPJ",access.Substring(6,14)),E("chNFe",access),
            E("dhEvento",now.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM-dd'T'HH:mm:sszzz",Inv)),
            E("tpEvento","110110"),E("nSeqEvento",sequence),E("verEvento","1.00"),detail);
        var signed = SignElement(E("evento",new XAttribute("versao","1.00"),info),certificate,key);
        var envelope = $"""<envEvento xmlns="{Ns}" versao="1.00"><idLote>{access.Substring(25,9)}</idLote>{signed}</envEvento>""";
        NfeSchemas.ValidateCorrection(envelope,detail.ToString(SaveOptions.DisableFormatting));
        return envelope;
    }

    /// <summary>Signs the selected fiscal element with the issuer credential.</summary>
    private static string SignElement(XElement element,X509Certificate2 certificate,RSA key)
    {
        var xml = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        xml.LoadXml(element.ToString(SaveOptions.DisableFormatting));
        var root = xml.DocumentElement!;
        var id = ((XmlElement)root.FirstChild!).GetAttribute("Id");
        var signature = new SignedXml(xml) { SigningKey = key };
        // Algorithms fixed by the NF-e signature schema. Only used for the local tpAmb=2 artifact.
        signature.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA1Url;
        var reference = new Reference("#"+id) { DigestMethod = SignedXml.XmlDsigSHA1Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigC14NTransform());
        signature.AddReference(reference);
        signature.KeyInfo.AddClause(new KeyInfoX509Data(certificate));
        signature.ComputeSignature();
        root.AppendChild(xml.ImportNode(signature.GetXml(),true));
        var output = xml.OuterXml;
        var persisted = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        persisted.LoadXml(output);
        var check = new SignedXml(persisted);
        check.LoadXml((XmlElement)persisted.DocumentElement!.LastChild!);
        if (!check.CheckSignature(certificate,true)) throw new CryptographicException();
        return output;
    }
}
