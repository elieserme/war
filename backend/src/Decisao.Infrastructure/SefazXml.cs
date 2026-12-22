using System.Security.Cryptography;
using System.Text;
using Decisao.Domain.Fiscal;
using System.Xml;
using System.Xml.Linq;

namespace Decisao.Infrastructure;

public enum FiscalAction { Status, Submit, Lookup, Cancel, InvoiceEvent }
public sealed record SefazReply(string Code,string? Protocol = null,string? Xml = null);

public static partial class SefazXml
{
    private static readonly XNamespace N = "http://www.portalfiscal.inf.br/nfe";
    private static readonly XNamespace Soap = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Ds = "http://www.w3.org/2000/09/xmldsig#";

    /// <summary>Reads a SEFAZ XML payload for structured validation.</summary>
    private static XElement Read(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml),new XmlReaderSettings {
            DtdProcessing = DtdProcessing.Prohibit,XmlResolver = null,MaxCharactersInDocument = 4000000 });
        return XElement.Load(reader,LoadOptions.PreserveWhitespace);
    }

    /// <summary>Extracts the identifying information needed to inspect the fiscal exchange.</summary>
    public static string? Inspect(string xml,string digest,string cnpj)
    {
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(xml))) != digest) return null;
        try
        {
            var root = Read(xml);
            var info = root.Element(N+"infNFe");
            var ide = info?.Element(N+"ide");
            var id = (string?)info?.Attribute("Id");
            if (root.Name != N+"NFe" || id is not { Length:47 } || !id.StartsWith("NFe",StringComparison.Ordinal) ||
                NfeJurisdiction.DispatchRoute(id[3..]) is not { } route || id.Substring(9,14) != cnpj ||
                (string?)ide?.Element(N+"tpEmis") != id[37].ToString() ||
                (string?)info?.Element(N+"emit")?.Element(N+"enderEmit")?.Element(N+"UF") != route.State ||
                (string?)ide?.Element(N+"tpAmb") != "2" || (string?)ide?.Element(N+"mod") != id.Substring(23,2) ||
                (string?)ide?.Element(N+"cUF") != route.Code || (string?)info?.Element(N+"emit")?.Element(N+"CNPJ") != cnpj ||
                (string?)root.Element(Ds+"Signature")?.Element(Ds+"SignedInfo")?.Element(Ds+"Reference")?.Attribute("URI") != "#"+id)
                return null;
            return id[3..];
        }
        catch (XmlException) { return null; }
    }

    /// <summary>Resolves the authorizer operation for the requested action.</summary>
    private static (string Service,string Method,string Result) Operation(FiscalAction action) => action switch {
        FiscalAction.Status => ("NFeStatusServico4","nfeStatusServicoNF","retConsStatServ"),
        FiscalAction.Submit => ("NFeAutorizacao4","nfeAutorizacaoLote","retEnviNFe"),
        FiscalAction.Cancel or FiscalAction.InvoiceEvent => ("NFeRecepcaoEvento4","nfeRecepcaoEvento","retEnvEvento"),
        FiscalAction.Lookup => ("NFeConsultaProtocolo4","nfeConsultaNF","retConsSitNFe"),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    /// <summary>Builds the SEFAZ envelope for the selected fiscal action.</summary>
    public static HttpRequestMessage Request(FiscalAction action,string key,string xml)
    {
        var route = NfeJurisdiction.DispatchRoute(key) ?? throw new InvalidDataException();
        var (service,method,_) = Operation(action);
        var ns = $"{N}/wsdl/{service}";
        var data = action switch {
            FiscalAction.Status => $"""<consStatServ xmlns="{N}" versao="4.00"><tpAmb>2</tpAmb><cUF>{route.Code}</cUF><xServ>STATUS</xServ></consStatServ>""",
            FiscalAction.Lookup => $"""<consSitNFe xmlns="{N}" versao="4.00"><tpAmb>2</tpAmb><xServ>CONSULTAR</xServ><chNFe>{key}</chNFe></consSitNFe>""",
            FiscalAction.Cancel or FiscalAction.InvoiceEvent => xml,
            _ => $"""<enviNFe xmlns="{N}" versao="4.00"><idLote>{key.Substring(25,9)}</idLote><indSinc>1</indSinc>{xml}</enviNFe>"""
        };
        var body = $"""<Envelope xmlns="{Soap}"><Body><nfeDadosMsg xmlns="{ns}">{data}</nfeDadosMsg></Body></Envelope>""";
        var content = new StringContent(body,Encoding.UTF8,"application/soap+xml");
        content.Headers.ContentType!.Parameters.Add(new("action",$"\"{ns}/{method}\""));
        return new(HttpMethod.Post,NfeHomologation.Endpoint(route,action)) { Content = content };
    }

    /// <summary>Interprets the response in the context of the action and expected key.</summary>
    public static SefazReply Parse(FiscalAction action,string response,string key,string xml)
    {
        if (action is FiscalAction.Cancel or FiscalAction.InvoiceEvent) throw new InvalidDataException();
        var route = NfeJurisdiction.DispatchRoute(key) ?? throw new InvalidDataException();
        var (service,_,result) = Operation(action);
        var root = Read(response);
        // Requires one unambiguous child element in the SEFAZ reply.
        XElement One(XElement e,XName name) => e.Elements(name).Take(2).ToArray() is [var one] ? one : throw new InvalidDataException();
        // Reads the authority's status code for the current response element.
        string Code(XElement e)
        {
            var value = One(e,N+"cStat").Value;
            if (value.Length is < 3 or > 4 || !value.All(char.IsAsciiDigit) || One(e,N+"tpAmb").Value != "2")
                throw new InvalidDataException();
            return value;
        }
        if (root.Name != Soap+"Envelope") throw new InvalidDataException();
        var wrapper = One(One(root,Soap+"Body"),XName.Get("nfeResultMsg",$"{N}/wsdl/{service}"));
        var reply = One(wrapper,N+result);
        var code = Code(reply);
        if (One(reply,N+"cUF").Value != route.Code || (string?)reply.Attribute("versao") != "4.00") throw new InvalidDataException();
        if (action == FiscalAction.Status) return new(code);
        if (action == FiscalAction.Lookup && One(reply,N+"chNFe").Value != key) throw new InvalidDataException();
        if (action == FiscalAction.Submit ? code != "104" : code is not ("100" or "150"))
            return new(code);
        var protocol = One(reply,N+"protNFe");
        var info = One(protocol,N+"infProt");
        if (One(info,N+"chNFe").Value != key) throw new InvalidDataException();
        code = Code(info);
        if (code is not ("100" or "150")) return new(code);
        var number = One(info,N+"nProt").Value;
        var reference = One(One(One(Read(xml),Ds+"Signature"),Ds+"SignedInfo"),Ds+"Reference");
        if (number.Length is not (15 or 17) || !number.All(char.IsAsciiDigit) ||
            One(info,N+"digVal").Value != One(reference,Ds+"DigestValue").Value) throw new InvalidDataException();
        return new(code,number,protocol.ToString(SaveOptions.DisableFormatting));
    }
}
