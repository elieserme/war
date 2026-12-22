using System.Text.Json;
using Decisao.Api.Auth;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record FiscalMailInput(Guid Id,string Key,string Recipient);

internal sealed partial class FiscalSefinService
{
    /// <summary>Returns the restricted test mailbox only when explicitly enabled and valid.</summary>
    private string? TestMailbox()
    {
        var config=http.RequestServices.GetRequiredService<IConfiguration>();
        var address=config["Mail:RestrictedRecipient"];
        return config.GetValue<bool>("Mail:EnableRestrictedNfse") && FiscalMail.ValidAddress(address) ? address : null;
    }

    /// <summary>Lists mail history or requests delivery to the restricted recipient for this invoice.</summary>
    internal async Task<IResult> FiscalMailHistory(Guid store,Guid id,FiscalMailInput? input=null)
    {
        if (await Check(store,input==null?"read":"manage") is { } denied) return denied;
        if (!can("sales.read") || !can("fiscal.read") || !can("fiscal.manage")) return Error(403,"forbidden");
        var doc=await Rows<LocalDocument>(store).SingleOrDefaultAsync(d=>d.Id==id && d.Model=="nfse",Ct);
        if (doc==null || !await VisibleSales(store).AnyAsync(s=>s.Id==doc.SaleId,Ct)) return Missing();
        var events=Rows<DocumentEvent>(store).Where(e=>e.DocumentId==id);
        var history=events.Where(e=>e.Action=="nfse_mail");
        if (input==null)
        {
            var rows=await history.OrderByDescending(e=>e.Revision).Take(20)
                .Select(e=>new {e.Id,e.Request,e.CreatedAt,e.Protocol}).ToListAsync(Ct);
            var ids=rows.Select(e=>Guid.Parse(e.Request)).ToArray();
            var jobs=await db.Set<PendingMail>().Where(j=>ids.Contains(j.Id))
                .Select(j=>new {j.Id,j.SentAt,j.Attempts,j.NextAttempt}).ToDictionaryAsync(j=>j.Id,Ct);
            http.Response.Headers.CacheControl="private, no-store";
            return Results.Ok(rows.Select(e=>
            {
                var job=jobs.GetValueOrDefault(Guid.Parse(e.Request));
                return new {e.Id,e.CreatedAt,key=e.Protocol,status=job==null?"unknown":job.SentAt!=null?"accepted":
                    job.Attempts>=6?"failed":job.Attempts>0?"retry":"pending",
                    attempts=job?.Attempts+(job?.SentAt!=null?1:0),acceptedAt=job?.SentAt,
                    nextAttempt=job is {SentAt:null,Attempts:<6}?job.NextAttempt:(DateTime?)null};
            }).ToArray());
        }
        if (!Ids.IsV7(input.Id) || input.Key is not {Length:50} || !FiscalMail.ValidAddress(input.Recipient))
            return Error(422,"invalid_fiscal_mail");
        var recipientHash=Digest(input.Recipient);
        var prior=await Rows<DocumentEvent>(store).SingleOrDefaultAsync(e=>e.Id==input.Id,Ct);
        if (prior!=null) return prior.DocumentId==id && prior.ActorId==db.Scope.ActorId &&
            prior.Action=="nfse_mail" && prior.Protocol==input.Key && prior.Reason==recipientHash ?
            Results.Ok(new {input.Id}) : Error(409,"event_conflict");
        if (TestMailbox()!=input.Recipient) return Error(409,"restricted_mailbox_required");
        if (doc.Status!="nfse_authorized" || doc.Protocol!=input.Key) return Error(409,"source_changed");
        var last=await history.Where(e=>e.Protocol==input.Key).OrderByDescending(e=>e.Revision).FirstOrDefaultAsync(Ct);
        if (last!=null)
        {
            var lastId=Guid.Parse(last.Request);
            if (await db.Set<PendingMail>().AnyAsync(j=>j.Id==lastId && (j.SentAt!=null || j.Attempts<6),Ct))
                return Error(409,"mail_already_requested");
        }
        var original=await events.Where(e=>e.Action=="nfse_link_event").Select(e=>e.Protocol).SingleOrDefaultAsync(Ct);
        var action=original==null?"nfse_archive":"nfse_candidate";
        var stored=await events.SingleAsync(e=>e.Action==action,Ct);
        var archive=JsonSerializer.Deserialize<SefinArchive>(stored.Request)!;
        if (archive.Key!=input.Key || Digest(archive.Xml)!=archive.Digest) return Error(409,"archive_mismatch");
        byte[] pdf;
        try
        {
            pdf=Decisao.Nfce.Danfse.Render(archive.Xml,input.Key,original==null?"AUTORIZADA":"AUTORIZADA - SUBSTITUTA",
                original==null?null:"Chave substituída: "+original);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or System.Xml.XmlException or ArgumentException)
        { return Error(409,"danfse_unavailable"); }
        var message=new MailMessageData(input.Recipient,"restricted_nfse",null,
            new FiscalMail(input.Key,archive.Xml,pdf,DateTime.UtcNow));
        var protector=http.RequestServices.GetRequiredService<MailProtection>().Protector;
        var job=new PendingMail { Payload=protector.Protect(JsonSerializer.Serialize(message)) };
        db.Add(job);
        Record(doc,input.Id,"nfse_mail",job.Id.ToString(),recipientHash);
        return Results.Json(new {input.Id},statusCode:202);
    }
}
