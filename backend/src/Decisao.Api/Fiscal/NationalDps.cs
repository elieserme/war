using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Nfce;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record DpsInput(Guid Id,int Series,long Number,int? AssessmentMode = null);

internal sealed partial class FiscalSefinService(FiscalContext context) : FiscalDocumentOperations(context)
{
    /// <summary>Builds the national service declaration for signing.</summary>
    internal async Task<IResult> SignDps(Guid store,Guid id,DpsInput input)
    {
        if (await Check(store,"issue") is { } denied) return denied;
        if (!can("sales.read")) return Error(403,"forbidden");
        if (!Ids.IsV7(input.Id) || input.Id == id || input.Series is < 1 or > 89999 ||
            input.Number is < 1 or > 999999999999999) return Error(422,"invalid_dps_number");
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(d => d.Id == id && d.Model == "nfse",Ct);
        if (doc == null) return Missing();
        await CommercialLock();
        var source = await VisibleSales(store).SingleOrDefaultAsync(s => s.Id == doc.SaleId,Ct);
        if (source == null) return Missing();
        var request = JsonSerializer.Serialize(input,Wire);
        var previous = await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e => e.Id == input.Id,Ct);
        if (previous != null)
            return previous.DocumentId == id && previous.ActorId == db.Scope.ActorId && previous.Action == "sign_dps" &&
                previous.Request == request ? Results.Ok(Summary(doc)) : Error(409,"event_conflict");
        if (doc.Status != "requested" || source.Status != "completed" || source.ReturnedAmount != 0)
            return Error(409,"source_changed");
        var data = JsonSerializer.Deserialize<JsonElement>(doc.Snapshot);
        var issuer = data.GetProperty("issuer");
        var cnpj = issuer.GetProperty("cnpj").GetString()!;
        var origin = issuer.GetProperty("municipality").GetString()!;
        var state = issuer.GetProperty("state").GetString()!;
        var regime = issuer.GetProperty("regime").GetString();
        if (regime is not ("mei" or "simples_nacional")) return Error(422,"unsupported_dps_regime");
        var mei = regime == "mei";
        if (mei ? input.AssessmentMode != null : input.AssessmentMode != 1)
            return Error(422,"unsupported_dps_regime");
        var context = JsonSerializer.Deserialize<DocumentInput>(doc.Request,Wire)!;
        if (issuer.GetProperty("serviceProvider").GetString() != "national" || !Regions.Matches(state,origin) ||
            !Regions.Matches(context.Destination,context.Municipality)) return Error(422,"invalid_dps_municipality");
        var lines = data.GetProperty("items").EnumerateArray().ToArray();
        var codes = lines.Select(l => l.GetProperty("tax").GetProperty("item").GetProperty("serviceCode").GetString()).Distinct().ToArray();
        if (codes.Length != 1 || !Digits(codes[0],6)) return Error(422,"invalid_dps_service_code");
        var total = data.GetProperty("total").GetDecimal();
        var gross = lines.Sum(l => l.GetProperty("tax").GetProperty("gross").GetDecimal());
        var discount = lines.Sum(l => l.GetProperty("tax").GetProperty("input").GetProperty("amounts").GetProperty("discount").GetDecimal());
        if (total <= 0 || gross - discount != total) return Error(409,"source_mismatch");
        var person = data.GetProperty("customerDocument").GetString();
        if (!string.IsNullOrEmpty(person) && !Cnpj.IsValid(person) && !Cnpj.IsValidCpf(person))
            return Error(422,"invalid_dps_customer");
        var dpsId = FormattableString.Invariant($"DPS{origin}2{cnpj}{input.Series:00000}{input.Number:000000000000000}");
        // CommercialLock serializes this check across the company's stores.
        if (await db.Set<DocumentEvent>().AnyAsync(e => e.TenantId == Tenant && e.CompanyId == CompanyId &&
            e.Action == "sign_dps" && e.Reason == dpsId,Ct)) return Error(409,"dps_number_used");
        var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,Regions.Zone(state,origin));
        var inv = CultureInfo.InvariantCulture;
        XNamespace ns = "http://www.sped.fazenda.gov.br/nfse";
        // Creates an element in the declaration's XML namespace.
        XElement E(string name,params object?[] values) => new(ns+name,values);
        var description = string.Join(" / ",lines.Select(l => l.GetProperty("product").GetProperty("name").GetString()));
        var im = issuer.GetProperty("municipalRegistration").GetString();
        var root = E("DPS",new XAttribute("versao","1.02"),
            E("infDPS",new XAttribute("Id",dpsId),E("tpAmb",2),E("dhEmi",now.ToString("yyyy-MM-dd'T'HH:mm:sszzz",inv)),
                E("verAplic","Decisao1"),E("serie",input.Series),E("nDPS",input.Number),
                E("dCompet",data.GetProperty("issueDate").GetString()),E("tpEmit",1),E("finNFSe",0),E("cLocEmi",origin),
                E("prest",E("CNPJ",cnpj),string.IsNullOrEmpty(im) ? null : E("IM",im),
                    E("regTrib",E("opSimpNac",mei ? 2 : 3),mei ? null : E("regApTribSN",1),E("regEspTrib",0))),
                string.IsNullOrEmpty(person) ? null : E("toma",E(person.Length == 11 ? "CPF" : "CNPJ",person),
                    data.GetProperty("customerName").GetString() is {Length:>0} name ? E("xNome",name) : null),
                E("indDest",0),
                E("serv",E("locPrest",E("cLocPrestacao",context.Municipality)),
                    E("cServ",E("cTribNac",codes[0]),E("xDescServ",description))),
                E("valores",E("vServPrest",E("vServ",gross.ToString("F2",inv))),
                    discount == 0 ? null : E("vDescCondIncond",E("vDescIncond",discount.ToString("F2",inv))),
                    E("trib",E("tribMun",E("tribISSQN",1),E("tpRetISSQN",1)),E("totTrib",E("indTotTrib",0))))));
        try
        {
            NfeSchemas.ValidateDps(root.ToString(SaveOptions.DisableFormatting));
            if (await Sign(doc,(cert,key) => doc.SignedXml = SignDeclaration(root,dpsId,cert,key)) is { } failure)
                return failure;
        }
        catch (XmlSchemaException) { return Error(422,"dps_schema_invalid"); }
        catch (XmlException) { return Error(422,"dps_schema_invalid"); }
        catch (ArgumentException) { return Error(422,"invalid_dps_content"); }
        doc.Digest = Digest(doc.SignedXml!);
        doc.Status = "dps_signed";
        Record(doc,input.Id,"sign_dps",request,dpsId);
        return Results.Ok(Summary(doc));
    }

    /// <summary>Signs the declaration using the establishment's certificate.</summary>
    private static string SignDeclaration(XElement root,string id,X509Certificate2 certificate,RSA key)
    {
        var xml = new XmlDocument { PreserveWhitespace = true,XmlResolver = null };
        xml.LoadXml(root.ToString(SaveOptions.DisableFormatting));
        var signed = new SignedXml(xml) { SigningKey = key };
        signed.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var reference = new Reference("#"+id) { DigestMethod = SignedXml.XmlDsigSHA256Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigC14NTransform());
        signed.AddReference(reference);
        signed.KeyInfo.AddClause(new KeyInfoX509Data(certificate));
        signed.ComputeSignature();
        xml.DocumentElement!.AppendChild(xml.ImportNode(signed.GetXml(),true));
        var output = xml.OuterXml;
        if (root.Name.LocalName=="pedRegEvento") NfeSchemas.ValidateNationalRequest(output);
        else NfeSchemas.ValidateDps(output);
        var check = new SignedXml(xml);
        check.LoadXml((XmlElement)xml.DocumentElement.LastChild!);
        if (!check.CheckSignature(certificate,true)) throw new CryptographicException();
        return output;
    }
}
