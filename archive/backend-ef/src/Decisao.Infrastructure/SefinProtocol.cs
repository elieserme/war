using System.Security.Cryptography.Xml;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Decisao.Infrastructure;

public interface ISefinTransport
{
    /// <summary>Exchanges the national service invoice request through the configured transport.</summary>
    Task<string> Exchange(FiscalPacket packet,HttpRequestMessage request,CancellationToken ct);
}

public sealed record SefinReplacement(string Key,string Reason,string Original,string OriginalDigest,string Xml,string Digest);
public sealed record SefinCancellation(string Key,int Code,string Reason,string Xml,string Digest);
public sealed record SefinArchive(string Key,string Number,string Xml,string Digest);

public static class SefinProtocol
{
    private const string Base = "https://sefin.producaorestrita.nfse.gov.br/API/SefinNacional/";
    private static readonly XNamespace N = "http://www.sped.fazenda.gov.br/nfse";
    private static readonly UTF8Encoding Utf8 = new(false,true);
    private const int Limit = 4*1024*1024;

    /// <summary>Computes a content digest for service invoice evidence.</summary>
    public static string Digest(string xml) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(xml)));
    /// <summary>Parses the national service XML for inspection.</summary>
    private static XElement Read(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')),new XmlReaderSettings {
            XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = Limit });
        return XElement.Load(reader);
    }
    /// <summary>Requires exactly one matching element in the national response.</summary>
    private static XElement One(XElement root,string name) =>
        root.Elements(N+name).Take(2).ToArray() is [var e] ? e : throw new InvalidDataException();

    /// <summary>Extracts the declaration identifier from XML.</summary>
    public static string Identify(string xml)
    {
        var root = Read(xml);
        var info = One(root,"infDPS");
        var id = (string?)info.Attribute("Id");
        if (root.Name != N+"DPS" || (string?)root.Attribute("versao") != "1.02" ||
            One(info,"tpAmb").Value != "2" || id is not {Length:45} || !id.StartsWith("DPS",StringComparison.Ordinal) ||
            !id[3..11].All(char.IsAsciiDigit) || !id[25..].All(char.IsAsciiDigit) ||
            !Decisao.Api.Common.Validation.Cnpj.IsValid(id.Substring(11,14)) || id[10]!='2' || id.Substring(11,14) != One(One(info,"prest"),"CNPJ").Value ||
            id.Substring(3,7) != One(info,"cLocEmi").Value || id.Substring(25,5) != One(info,"serie").Value.PadLeft(5,'0') ||
            id[30..] != One(info,"nDPS").Value.PadLeft(15,'0')) throw new InvalidDataException();
        return id;
    }
    /// <summary>Checks the national invoice key before using it for lookup.</summary>
    private static bool ValidKey(string key) => key.Length == 50 && key.All(char.IsAsciiLetterOrDigit);
    /// <summary>Builds the national request for the current fiscal packet.</summary>
    public static HttpRequestMessage Request(FiscalPacket packet,bool submit,string? key = null)
    {
        if (Identify(packet.Xml) != packet.Key || key != null && (!ValidKey(key) || submit)) throw new InvalidDataException();
        if (!submit) return new(HttpMethod.Get,Base+(key == null ? "dps/"+packet.Key : "nfse/"+key));
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer,CompressionLevel.Fastest,true)) zip.Write(Utf8.GetBytes(packet.Xml));
        return new(HttpMethod.Post,Base+"nfse") {
            Content = JsonContent.Create(new { dpsXmlGZipB64 = Convert.ToBase64String(buffer.ToArray()) }) };
    }

    private sealed record Response(int? TipoAmbiente,string? IdDps,string? ChaveAcesso,string? NfseXmlGZipB64);
    /// <summary>Interprets a service response against the expected declaration.</summary>
    private static Response Parse(string json,string id)
    {
        var result = JsonSerializer.Deserialize<Response>(json,JsonSerializerOptions.Web) ?? throw new InvalidDataException();
        if (result.TipoAmbiente is not (null or 2) || result.IdDps != null && result.IdDps != id)
            throw new InvalidDataException();
        return result;
    }
    /// <summary>Extracts the service invoice access key.</summary>
    public static string AccessKey(string json,string id)
    {
        var key = Parse(json,id).ChaveAcesso;
        return key != null && ValidKey(key) ? key : throw new InvalidDataException();
    }
    /// <summary>Checks the returned service document against the expected evidence.</summary>
    private static void Verify(string xml,string key)
    {
        var document = new XmlDocument { PreserveWhitespace=true,XmlResolver=null };
        using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')),new XmlReaderSettings {
            XmlResolver=null,DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=Limit });
        document.Load(reader);
        var root = document.DocumentElement!;
        var signatures = root.ChildNodes.OfType<XmlElement>().Where(e => e.NamespaceURI==SignedXml.XmlDsigNamespaceUrl &&
            e.LocalName=="Signature").Take(2).ToArray();
        if (signatures.Length!=1) throw new InvalidDataException();
        var check = new SignedXml(document);
        check.LoadXml(signatures[0]);
        if (check.SignedInfo?.References.Count!=1 || check.SignedInfo.References[0] is not Reference reference ||
            reference.Uri!="#"+key || !check.CheckSignature()) throw new InvalidDataException();
    }

    /// <summary>Decodes the national payload before document inspection.</summary>
    public static SefinArchive Decode(string json,FiscalPacket packet,string? expected = null)
    {
        var response = Parse(json,packet.Key);
        var key = expected ?? response.ChaveAcesso;
        if (key == null || !ValidKey(key) || response.ChaveAcesso != null && response.ChaveAcesso != key ||
            response.NfseXmlGZipB64 is not { Length: > 0 and <= 1048576 } encoded) throw new InvalidDataException();
        var xml=Inflate(encoded);
        return Invoice(xml,key,packet);
    }

    /// <summary>Decompresses the returned service document for validation.</summary>
    private static string Inflate(string encoded)
    {
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(encoded)),CompressionMode.Decompress);
        using var data = new MemoryStream();
        var chunk = new byte[8192];
        int count;
        while ((count=zip.Read(chunk)) != 0)
        {
            if (data.Length+count > Limit) throw new InvalidDataException();
            data.Write(chunk,0,count);
        }
        return Utf8.GetString(data.ToArray());
    }

    /// <summary>Builds the request for cancellation of a national invoice.</summary>
    internal static HttpRequestMessage Cancellation(FiscalPacket packet,SefinCancellation cancel,bool submit)
    {
        var key=cancel.Key;
        if (!ValidKey(key) || key.Substring(9,14)!=packet.Key.Substring(11,14) || Digest(cancel.Xml)!=cancel.Digest)
            throw new InvalidDataException();
        var url=Base+"nfse/"+key+"/eventos";
        if (!submit) return new(HttpMethod.Get,url+"/101101/1");
        using var buffer=new MemoryStream();
        using (var gzip=new GZipStream(buffer,CompressionLevel.Fastest,true)) gzip.Write(Utf8.GetBytes(cancel.Xml));
        return new(HttpMethod.Post,url) { Content=JsonContent.Create(new {
            pedidoRegistroEventoXmlGZipB64=Convert.ToBase64String(buffer.ToArray()) }) };
    }

    private sealed record EventResponse(int TipoAmbiente,string? EventoXmlGZipB64);
    /// <summary>Requests the replacement event for the original invoice.</summary>
    internal static HttpRequestMessage ReplacementEvent(string original)
    {
        if (!ValidKey(original)) throw new InvalidDataException();
        return new(HttpMethod.Get,Base+"nfse/"+original+"/eventos/105102/1");
    }

    /// <summary>Checks cancellation evidence and returns the verified archive.</summary>
    internal static SefinArchive Confirm(string json,SefinCancellation cancel) =>
        ConfirmEvent(json,cancel.Key,"101101",detail=>XNode.DeepEquals(detail,One(Read(cancel.Xml),"infPedReg")));

    /// <summary>Checks the link between the original and replacement invoices.</summary>
    internal static SefinArchive ConfirmReplacement(string json,SefinReplacement replacement,string key) =>
        ConfirmEvent(json,replacement.Key,"105102",detail=>
        {
            var change=One(detail,"e105102");
            return key!=replacement.Key && One(change,"chSubstituta").Value==key &&
                One(change,"cMotivo").Value=="99" && One(change,"xMotivo").Value==replacement.Reason &&
                One(change,"xDesc").Value=="Cancelamento de NFS-e por Substituição";
        });

    /// <summary>Validates an event against the original key and required event code.</summary>
    private static SefinArchive ConfirmEvent(string json,string original,string code,Func<XElement,bool> matches)
    {
        var response=JsonSerializer.Deserialize<EventResponse>(json,JsonSerializerOptions.Web);
        if (response is not {TipoAmbiente:2,EventoXmlGZipB64:{Length:>0 and <=1048576} encoded})
            throw new InvalidDataException();
        var xml=Inflate(encoded);
        var root=Read(xml);
        var info=One(root,"infEvento");
        var request=One(info,"pedRegEvento");
        var detail=One(request,"infPedReg");
        var id="EVT"+original+code+"001";
        var number=One(info,"nDFSe").Value;
        if (number.Length is <1 or >13 || !number.All(char.IsAsciiDigit) ||
            !DateTimeOffset.TryParse(One(info,"dhProc").Value,System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out _) || string.IsNullOrWhiteSpace(One(info,"verAplic").Value))
            throw new InvalidDataException();
        if (root.Name!=N+"evento" || (string?)root.Attribute("versao")!="1.02" ||
            (string?)info.Attribute("Id")!=id || One(info,"ambGer").Value!="2" ||
            One(info,"nSeqEvento").Value is not ("1" or "001") ||
            (string?)request.Attribute("versao")!="1.02" || One(detail,"tpAmb").Value!="2" ||
            One(detail,"chNFSe").Value!=original || (string?)detail.Attribute("Id")!="PRE"+original+code ||
            !matches(detail)) throw new InvalidDataException();
        Verify(xml,id);
        return new(original,number,xml,Digest(xml));
    }

    /// <summary>Binds the returned invoice XML to its expected key and fiscal packet.</summary>
    private static SefinArchive Invoice(string xml,string key,FiscalPacket packet)
    {
        var root = Read(xml);
        var info = One(root,"infNFSe");
        var number = One(info,"nNFSe").Value;
        var embedded = One(info,"DPS");
        if (root.Name != N+"NFSe" || (string?)root.Attribute("versao") != "1.02" ||
            (string?)info.Attribute("Id") != "NFS"+key || One(info,"cStat").Value is not ("100" or "107") ||
            number.Length is < 1 or > 13 || !number.All(char.IsAsciiDigit) ||
            key.Substring(9,14) != packet.Key.Substring(11,14) || key.Substring(23,13) != number.PadLeft(13,'0') ||
            One(One(info,"emit"),"CNPJ").Value != packet.Key.Substring(11,14) ||
            (string?)embedded.Attribute("versao")!="1.02" ||
            !XNode.DeepEquals(One(embedded,"infDPS"),One(Read(packet.Xml),"infDPS"))) throw new InvalidDataException();
        Verify(xml,"NFS"+key);
        return new(key,number,xml,Digest(xml));
    }
}
