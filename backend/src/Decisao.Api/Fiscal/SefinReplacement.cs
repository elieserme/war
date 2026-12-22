using Decisao.Nfce;
using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record ReplaceInput(Guid Id,int Series,long Number,string Description,string Reason,string OriginalKey);

internal sealed partial class FiscalSefinService
{
    /// <summary>Links a replacement service invoice to the original document.</summary>
    internal async Task<IResult> ReplaceService(Guid store,Guid id,ReplaceInput input)
    {
        if (await Check(store,"manage") is { } denied) return denied;
        if (!can("sales.read") || !can("sales.cancel") || !can("fiscal.issue")) return Error(403,"forbidden");
        if (!http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Fiscal:EnableSefinRestricted"))
            return Error(409,"sefin_disabled");
        if (!Ids.IsV7(input.Id) || input.Id==id || input.Series is <1 or >89999 ||
            input.Number is <1 or >999999999999999 || input.OriginalKey is not {Length:50} ||
            input.Reason is not {Length:>=15 and <=255} reason || reason.Trim()!=reason || reason.Any(char.IsControl) ||
            input.Description is not {Length:>=1 and <=2000} text || text.Trim()!=text || text.Any(char.IsControl))
            return Error(422,"invalid_replacement");
        await CommercialLock();
        var doc=await Rows<LocalDocument>(store).SingleOrDefaultAsync(d=>d.Id==id && d.Model=="nfse",Ct);
        if (doc==null) return Missing();
        var sale=await VisibleSales(store).SingleOrDefaultAsync(s=>s.Id==doc.SaleId,Ct);
        if (sale==null) return Missing();
        var request=JsonSerializer.Serialize(input,Wire);
        var previous=await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e=>e.Id==input.Id,Ct);
        if (previous!=null) return previous.DocumentId==id && previous.Action=="nfse_replace" &&
            previous.ActorId==db.Scope.ActorId && previous.Request==request ?
            Results.Ok(new {id,doc.Status}) : Error(409,"event_conflict");
        var events=Rows<DocumentEvent>(store).Where(e=>e.DocumentId==id);
        if (doc.Status!="nfse_authorized" || doc.Protocol!=input.OriginalKey || sale.Status!="completed" ||
            sale.ReturnedAmount!=0 || await events.AnyAsync(e=>e.Action=="nfse_replace",Ct))
            return Error(409,"replacement_unavailable");
        var invoice=JsonSerializer.Deserialize<SefinArchive>((await events.SingleAsync(e=>e.Action=="nfse_archive",Ct)).Request)!;
        if (doc.SignedXml==null || Digest(doc.SignedXml)!=doc.Digest || invoice.Key!=doc.Protocol ||
            Digest(invoice.Xml)!=invoice.Digest) return Error(409,"archive_mismatch");
        var original=SefinProtocol.Identify(doc.SignedXml);
        var dpsId=FormattableString.Invariant($"{original[..25]}{input.Series:00000}{input.Number:000000000000000}");
        if (await db.Set<DocumentEvent>().AnyAsync(e=>e.TenantId==Tenant && e.CompanyId==CompanyId &&
            e.Action=="sign_dps" && e.Reason==dpsId,Ct)) return Error(409,"dps_number_used");
        XNamespace ns="http://www.sped.fazenda.gov.br/nfse";
        var root=XElement.Parse(doc.SignedXml);
        root.Elements(XName.Get("Signature","http://www.w3.org/2000/09/xmldsig#")).Remove();
        var info=root.Element(ns+"infDPS")!;
        var description=info.Element(ns+"serv")!.Element(ns+"cServ")!.Element(ns+"xDescServ")!;
        if (description.Value==text) return Error(422,"unchanged_description");
        description.Value=text;
        info.SetAttributeValue("Id",dpsId);
        info.Element(ns+"serie")!.SetValue(input.Series);
        info.Element(ns+"nDPS")!.SetValue(input.Number);
        var issuer=JsonSerializer.Deserialize<JsonElement>(doc.Snapshot).GetProperty("issuer");
        var zone=Regions.Zone(issuer.GetProperty("state").GetString()!,original.Substring(3,7));
        info.Element(ns+"dhEmi")!.Value=TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,zone)
            .ToString("yyyy-MM-ddTHH:mm:sszzz",CultureInfo.InvariantCulture);
        info.Element(ns+"prest")!.AddBeforeSelf(new XElement(ns+"subst",new XElement(ns+"chSubstda",doc.Protocol),
            new XElement(ns+"cMotivo","99"),new XElement(ns+"xMotivo",reason)));
        string signed="";
        try
        {
            if (await Sign(doc,(cert,key)=>signed=SignDeclaration(root,dpsId,cert,key)) is { } failure) return failure;
        }
        catch (Exception ex) when (ex is System.Xml.Schema.XmlSchemaException or System.Xml.XmlException or ArgumentException)
        { return Error(422,"dps_schema_invalid"); }
        var replacement=new SefinReplacement(doc.Protocol,reason,doc.SignedXml,doc.Digest!,signed,Digest(signed));
        doc.Status="nfse_replace_pending";
        Record(doc,input.Id,"nfse_replace",request);
        Record(doc,Ids.New(),"sign_dps",JsonSerializer.Serialize(replacement),dpsId);
        return Results.Json(new {id,doc.Status},statusCode:202);
    }
}
