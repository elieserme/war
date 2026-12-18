using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    internal async Task<IResult> Sefin(Guid store,Guid id,string action,RecheckInput? input=null)
    {
        var permission = action switch { "send"=>"issue","recheck"=>"manage",_=>"read" };
        if (await Check(store,permission) is { } denied) return denied;
        if (!can("sales.read")) return Error(403,"forbidden");
        if (action=="send") await CommercialLock();
        var doc=await Rows<LocalDocument>(store).SingleOrDefaultAsync(d=>d.Id==id && d.Model=="nfse",Ct);
        if (doc==null) return Missing();
        var enabled=http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Fiscal:EnableSefinRestricted");
        var sale=await VisibleSales(store).SingleOrDefaultAsync(s=>s.Id==doc.SaleId,Ct);
        if (sale==null) return Missing();
        var events=Rows<DocumentEvent>(store).Where(e=>e.DocumentId==id);
        if (action=="xml")
        {
            if (doc.Status!="nfse_authorized") return Missing();
            var stored=await events.SingleAsync(e=>e.Action=="nfse_archive",Ct);
            var archive=JsonSerializer.Deserialize<SefinArchive>(stored.Request)!;
            if (doc.Protocol!=archive.Key || SefinProtocol.Digest(archive.Xml)!=archive.Digest) return Error(409,"archive_mismatch");
            return Results.Content(archive.Xml,"application/xml");
        }
        if (doc.Status!="dps_signed" && !doc.Status.StartsWith("nfse_",StringComparison.Ordinal))
            return Error(409,"signed_dps_required");
        var rechecked=await events.AnyAsync(e=>e.Action=="nfse_recheck",Ct);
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
            if (prior!=null) return prior.DocumentId==id && prior.Action=="nfse_recheck" && prior.ActorId==db.Scope.ActorId &&
                prior.Reason==reason ? Results.Ok(new {id,doc.Status}) : Error(409,"event_conflict");
            if (rechecked || doc.Status!="nfse_review") return Error(409,"recheck_unavailable");
            doc.Status="nfse_lookup";
            Record(doc,input.Id,"nfse_recheck","{}",reason);
            return Results.Json(new {id,doc.Status},statusCode:202);
        }
        var latest=await events.Where(e=>e.Revision==doc.Revision).Select(e=>new {e.Reason,e.CreatedAt}).SingleAsync(Ct);
        return Results.Ok(new {id,doc.Status,enabled,environment="restricted",key=doc.Protocol,latest.CreatedAt,
            number=doc.Status=="nfse_authorized"?latest.Reason:null,problem=doc.Status=="nfse_review"?latest.Reason:null,
            attempts=await events.CountAsync(e=>e.Action=="nfse_attempt",Ct),canRecheck=!rechecked && doc.Status=="nfse_review"});
    }
}
