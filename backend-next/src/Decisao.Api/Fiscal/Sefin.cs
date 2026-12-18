using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record NationalCancel(Guid Id,int Code,string Reason);

internal sealed partial class FiscalService
{
    internal async Task<IResult> Sefin(Guid store,Guid id,string action,RecheckInput? input=null,NationalCancel? cancel=null)
    {
        var permission = action switch { "send"=>"issue","recheck" or "cancel"=>"manage",_=>"read" };
        if (await Check(store,permission) is { } denied) return denied;
        if (!can("sales.read")) return Error(403,"forbidden");
        if (action=="send") await CommercialLock();
        var doc=await Rows<LocalDocument>(store).SingleOrDefaultAsync(d=>d.Id==id && d.Model=="nfse",Ct);
        if (doc==null) return Missing();
        var enabled=http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Fiscal:EnableSefinRestricted");
        var sale=await VisibleSales(store).SingleOrDefaultAsync(s=>s.Id==doc.SaleId,Ct);
        if (sale==null) return Missing();
        var events=Rows<DocumentEvent>(store).Where(e=>e.DocumentId==id);
        var cancelling=doc.Status.StartsWith("nfse_cancel",StringComparison.Ordinal);
        var authorized=doc.Status=="nfse_authorized" || cancelling;
        if (action=="cancel")
        {
            if (!can("sales.cancel")) return Error(403,"forbidden");
            if (!enabled) return Error(409,"sefin_disabled");
            if (cancel==null || !Ids.IsV7(cancel.Id) || cancel.Code is not (1 or 2 or 9) ||
                cancel.Reason is not {Length:>=15 and <=255} reason || reason.Trim()!=reason || reason.Any(char.IsControl))
                return Error(422,"invalid_cancellation");
            var prior=await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e=>e.Id==cancel.Id,Ct);
            if (prior!=null) return prior.DocumentId==id && prior.Action=="nfse_cancel" && prior.ActorId==db.Scope.ActorId &&
                JsonSerializer.Deserialize<SefinCancellation>(prior.Request) is { } saved && saved.Code==cancel.Code &&
                saved.Reason==reason ? Results.Ok(new {id,doc.Status}) : Error(409,"event_conflict");
            if (doc.Status!="nfse_authorized" || doc.Protocol is not {Length:50} key) return Error(409,"authorization_required");
            var invoice=JsonSerializer.Deserialize<SefinArchive>((await events.SingleAsync(e=>e.Action=="nfse_archive",Ct)).Request)!;
            if (invoice.Key!=key || Digest(invoice.Xml)!=invoice.Digest || doc.SignedXml==null ||
                Digest(doc.SignedXml)!=doc.Digest || SefinProtocol.Identify(doc.SignedXml).Substring(11,14)!=key.Substring(9,14))
                return Error(409,"archive_mismatch");
            XNamespace ns="http://www.sped.fazenda.gov.br/nfse";
            var requestId="PRE"+key+"101101";
            var root=new XElement(ns+"pedRegEvento",new XAttribute("versao","1.02"),
                new XElement(ns+"infPedReg",new XAttribute("Id",requestId),
                    new XElement(ns+"tpAmb",2),new XElement(ns+"verAplic","Decisao_1.0"),
                    new XElement(ns+"dhEvento",DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-3))
                        .ToString("yyyy-MM-ddTHH:mm:sszzz",System.Globalization.CultureInfo.InvariantCulture)),
                    new XElement(ns+"CNPJAutor",key.Substring(9,14)),new XElement(ns+"chNFSe",key),
                    new XElement(ns+"e101101",new XElement(ns+"xDesc","Cancelamento de NFS-e"),
                        new XElement(ns+"cMotivo",cancel.Code),new XElement(ns+"xMotivo",reason))));
            string signed="";
            try
            {
                if (await Sign(doc,(cert,rsa)=>signed=SignDeclaration(root,requestId,cert,rsa)) is { } failure) return failure;
            }
            catch (Exception ex) when (ex is System.Xml.Schema.XmlSchemaException or System.Xml.XmlException or ArgumentException)
            { return Error(422,"invalid_cancellation"); }
            doc.Status="nfse_cancel_pending";
            Record(doc,cancel.Id,"nfse_cancel",JsonSerializer.Serialize(new SefinCancellation(key,cancel.Code,reason,signed,Digest(signed))));
            return Results.Json(new {id,doc.Status},statusCode:202);
        }
        if (action is "xml" or "event")
        {
            if (!authorized || action=="event" && doc.Status!="nfse_cancelled") return Missing();
            var archiveAction=action=="event"?"nfse_cancel_archive":"nfse_archive";
            var stored=await events.SingleAsync(e=>e.Action==archiveAction,Ct);
            var archive=JsonSerializer.Deserialize<SefinArchive>(stored.Request)!;
            if (doc.Protocol!=archive.Key || SefinProtocol.Digest(archive.Xml)!=archive.Digest) return Error(409,"archive_mismatch");
            return Results.Content(archive.Xml,"application/xml");
        }
        if (doc.Status!="dps_signed" && !doc.Status.StartsWith("nfse_",StringComparison.Ordinal))
            return Error(409,"signed_dps_required");
        var retryAction=cancelling?"nfse_cancel_recheck":"nfse_recheck";
        var review=doc.Status is "nfse_review" or "nfse_cancel_review";
        var rechecked=await events.AnyAsync(e=>e.Action==retryAction,Ct);
        if (action=="send" && doc.Status=="dps_signed")
        {
            if (!enabled) return Error(409,"sefin_disabled");
            if (sale.Status!="completed" || sale.ReturnedAmount!=0) return Error(409,"source_changed");
            if (doc.SignedXml==null || Digest(doc.SignedXml)!=doc.Digest) return Error(409,"archive_mismatch");
            var key=SefinProtocol.Identify(doc.SignedXml);
            if (!await events.AnyAsync(e=>e.Action=="sign_dps" && e.Reason==key,Ct)) return Error(409,"archive_mismatch");
            doc.Status="nfse_pending";
            Record(doc,Ids.New(),"nfse_enqueue","{}");
            return Results.Json(new {id,doc.Status},statusCode:202);
        }
        if (action=="recheck")
        {
            if (!enabled) return Error(409,"sefin_disabled");
            if (input==null || !Ids.IsV7(input.Id) || input.Reason?.Trim() is not {Length:>=10 and <=500} reason ||
                reason.Any(char.IsControl)) return Error(422,"invalid_recheck");
            var prior=await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e=>e.Id==input.Id,Ct);
            if (prior!=null) return prior.DocumentId==id && prior.Action==retryAction && prior.ActorId==db.Scope.ActorId &&
                prior.Reason==reason ? Results.Ok(new {id,doc.Status}) : Error(409,"event_conflict");
            if (rechecked || !review) return Error(409,"recheck_unavailable");
            doc.Status=cancelling?"nfse_cancel_lookup":"nfse_lookup";
            Record(doc,input.Id,retryAction,"{}",reason);
            return Results.Json(new {id,doc.Status},statusCode:202);
        }
        var latest=await events.Where(e=>e.Revision==doc.Revision).Select(e=>new {e.Reason,e.CreatedAt}).SingleAsync(Ct);
        return Results.Ok(new {id,doc.Status,enabled,environment="restricted",key=doc.Protocol,latest.CreatedAt,
            number=authorized?await events.Where(e=>e.Action=="nfse_archive").Select(e=>e.Reason).SingleAsync(Ct):null,
            canCancel=can("sales.cancel") && can("fiscal.manage") && doc.Status=="nfse_authorized",problem=review?latest.Reason:null,
            attempts=await events.CountAsync(e=>e.Action==(cancelling?"nfse_cancel_attempt":"nfse_attempt"),Ct),canRecheck=!rechecked && review});
    }
}
