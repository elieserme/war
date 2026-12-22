using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record NationalCancel(Guid Id,int Code,string Reason,string? Key=null);

internal sealed partial class FiscalSefinService
{
    /// <summary>Handles national service invoice submission state for the selected document.</summary>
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
        var replacing=doc.Status.StartsWith("nfse_replace_",StringComparison.Ordinal);
        var linking=doc.Status.StartsWith("nfse_link_",StringComparison.Ordinal);
        var authorized=doc.Status=="nfse_authorized" || cancelling || replacing || linking;
        var replaced=await events.AnyAsync(e=>e.Action=="nfse_replaced",Ct);
        var currentArchive=replaced?"nfse_candidate":"nfse_archive";
        if (action is "pdf" or "original-pdf")
        {
            var original=action=="original-pdf";
            if (!authorized || original && !replaced) return Missing();
            var archiveName=original?"nfse_archive":currentArchive;
            var stored=await events.SingleAsync(e=>e.Action==archiveName,Ct);
            var archive=JsonSerializer.Deserialize<SefinArchive>(stored.Request)!;
            var oldKey=replaced?await events.Where(e=>e.Action=="nfse_link_event").Select(e=>e.Protocol).SingleAsync(Ct):null;
            if (archive.Key!=(original?oldKey:doc.Protocol) || Digest(archive.Xml)!=archive.Digest)
                return Error(409,"archive_mismatch");
            if (http.Request.Query.TryGetValue("key",out var expectedKey) && expectedKey.ToString()!=archive.Key)
                return Error(409,"source_changed");
            var status=original?"SUBSTITUÍDA":doc.Status=="nfse_cancelled"?"CANCELADA":
                cancelling?"CANCELAMENTO SEM CONFIRMAÇÃO":replacing || linking?"SUBSTITUIÇÃO SEM CONFIRMAÇÃO":
                replaced?"AUTORIZADA - SUBSTITUTA":"AUTORIZADA";
            var related=original?"Chave da substituta: "+doc.Protocol:replaced?"Chave substituída: "+oldKey:null;
            try
            {
                var bytes=Decisao.Nfce.Danfse.Render(archive.Xml,archive.Key,status,related);
                http.Response.Headers.CacheControl="private, no-store";
                return Results.File(bytes,"application/pdf","DANFSe-"+archive.Key+".pdf");
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException or System.Xml.XmlException or ArgumentException)
            { return Error(409,"danfse_unavailable"); }
        }
        if (action is "original" or "original-dps" or "replacement")
        {
            if (!replaced) return Missing();
            var signed=await events.Where(e=>e.Action=="sign_dps").OrderByDescending(e=>e.Revision).FirstAsync(Ct);
            var change=JsonSerializer.Deserialize<SefinReplacement>(signed.Request)!;
            if (action=="original-dps")
                return Digest(change.Original)==change.OriginalDigest?Results.Content(change.Original,"application/xml"):Error(409,"archive_mismatch");
            var name=action=="original"?"nfse_archive":"nfse_link_event";
            var saved=JsonSerializer.Deserialize<SefinArchive>((await events.SingleAsync(e=>e.Action==name,Ct)).Request)!;
            if (saved.Key!=change.Key || Digest(saved.Xml)!=saved.Digest) return Error(409,"archive_mismatch");
            return Results.Content(saved.Xml,"application/xml");
        }
        if (action=="cancel")
        {
            if (!can("sales.cancel")) return Error(403,"forbidden");
            if (!enabled) return Error(409,"sefin_disabled");
            if (cancel==null || !Ids.IsV7(cancel.Id) || cancel.Code is not (1 or 2 or 9) ||
                cancel.Reason is not {Length:>=15 and <=255} reason || reason.Trim()!=reason || reason.Any(char.IsControl))
                return Error(422,"invalid_cancellation");
            if ((replaced || cancel.Key!=null) && cancel.Key!=doc.Protocol) return Error(409,"source_changed");
            var prior=await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e=>e.Id==cancel.Id,Ct);
            if (prior!=null) return prior.DocumentId==id && prior.Action=="nfse_cancel" && prior.ActorId==db.Scope.ActorId &&
                JsonSerializer.Deserialize<SefinCancellation>(prior.Request) is { } saved && saved.Code==cancel.Code &&
                saved.Reason==reason ? Results.Ok(new {id,doc.Status}) : Error(409,"event_conflict");
            if (doc.Status!="nfse_authorized" || doc.Protocol is not {Length:50} key) return Error(409,"authorization_required");
            var invoice=JsonSerializer.Deserialize<SefinArchive>((await events.SingleAsync(e=>e.Action==currentArchive,Ct)).Request)!;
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
            var archiveAction=action=="event"?"nfse_cancel_archive":currentArchive;
            var stored=await events.SingleAsync(e=>e.Action==archiveAction,Ct);
            var archive=JsonSerializer.Deserialize<SefinArchive>(stored.Request)!;
            if (doc.Protocol!=archive.Key || SefinProtocol.Digest(archive.Xml)!=archive.Digest) return Error(409,"archive_mismatch");
            return Results.Content(archive.Xml,"application/xml");
        }
        if (doc.Status!="dps_signed" && !doc.Status.StartsWith("nfse_",StringComparison.Ordinal))
            return Error(409,"signed_dps_required");
        var prefix=cancelling?"nfse_cancel_":replacing?"nfse_replace_":linking?"nfse_link_":"nfse_";
        var retryAction=prefix+"recheck";
        var review=doc.Status==prefix+"review";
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
            doc.Status=prefix+"lookup";
            Record(doc,input.Id,retryAction,"{}",reason);
            return Results.Json(new {id,doc.Status},statusCode:202);
        }
        var latest=await events.Where(e=>e.Revision==doc.Revision).Select(e=>new {e.Reason,e.CreatedAt}).SingleAsync(Ct);
        return Results.Ok(new {id,doc.Status,enabled,environment="restricted",key=doc.Protocol,latest.CreatedAt,
            originalKey=replaced?await events.Where(e=>e.Action=="nfse_archive").Select(e=>e.Protocol).SingleAsync(Ct):null,
            mailEnabled=can("fiscal.manage") && TestMailbox()!=null,
            hasMail=can("fiscal.manage") && await events.AnyAsync(e=>e.Action=="nfse_mail",Ct),
            canReplace=!replaced && doc.Status=="nfse_authorized" && can("fiscal.manage") && can("sales.cancel") && can("fiscal.issue"),
            number=authorized?await events.Where(e=>e.Action==currentArchive).Select(e=>e.Reason).SingleAsync(Ct):null,
            canCancel=can("sales.cancel") && can("fiscal.manage") && doc.Status=="nfse_authorized",problem=review?latest.Reason:null,
            attempts=await events.CountAsync(e=>e.Action==prefix+"attempt",Ct),canRecheck=!rechecked && review});
    }
}
