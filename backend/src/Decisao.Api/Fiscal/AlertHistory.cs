using Decisao.Api.Auth;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalMonitoringService(FiscalContext context) : FiscalService(context)
{
    /// <summary>Checks whether the actor may review fiscal delivery failures.</summary>
    private bool CanReviewAlerts() => can("fiscal.manage") && can("fiscal.read") && can("sales.read") && can("sales.view_all");

    /// <summary>Lists alert attempts for the selected establishment.</summary>
    internal async Task<IResult> AlertHistory(Guid store,Guid? before,string? filter)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!CanReviewAlerts()) return Error(403,"forbidden");
        if (filter is not (null or "pending" or "retry" or "failed" or "accepted" or "suppressed" or "settings" or "unknown"))
            return Error(422,"invalid_alert_filter");
        http.Response.Headers.CacheControl="private, no-store";
        var records=Rows<AlertRecord>(store);
        var rows=from e in records
                 join m in db.Set<PendingMail>() on e.JobId equals (Guid?)m.Id into jobs
                 from j in jobs.DefaultIfEmpty()
                 select new {e.Id,e.Kind,e.CreatedAt,e.ActorId,e.Recipient,e.Occurrences,e.Reason,e.RetryOf,e.Settings,
                     status=e.JobId==null?"settings":j==null?"unknown":j.SentAt!=null?"accepted":
                         j.Attempts>=6?"failed":j.NextAttempt==DateTime.MaxValue?"suppressed":j.Attempts>0?"retry":"pending",
                     failures=(int?)j.Attempts,acceptedAt=j.SentAt,next=(DateTime?)j.NextAttempt,
                     retried=records.Any(x=>x.RetryOf==e.Id)};
        if (filter!=null) rows=rows.Where(x=>x.status==filter);
        if (before.HasValue) rows=rows.Where(x=>x.Id.CompareTo(before.Value)<0);
        var page=await rows.OrderByDescending(x=>x.Id).Take(51).ToListAsync(Ct);
        var items=page.Take(50).Select(x=>new {
            x.Id,x.CreatedAt,x.ActorId,x.Kind,x.Recipient,x.Occurrences,x.Reason,x.RetryOf,x.status,x.acceptedAt,
            label=FiscalNotice.Rules.TryGetValue(x.Kind,out var rule)?rule.Label:x.Kind,
            settings=x.Settings==null?(JsonElement?)null:JsonSerializer.Deserialize<JsonElement>(x.Settings),
            attempts=(x.failures??0)+(x.acceptedAt!=null?1:0),
            nextAttempt=x.status is "pending" or "retry"?x.next:null,
            canRetry=x.status=="failed" && !x.retried && x.RetryOf==null
        });
        return Results.Ok(new {items,next=page.Count>50?(Guid?)page[49].Id:null});
    }

    /// <summary>Requests another attempt for an eligible failed alert.</summary>
    internal async Task<IResult> RetryAlert(Guid store,Guid id,RecheckInput input)
    {
        if (await Check(store,"manage") is { } denied) return denied;
        if (!CanReviewAlerts()) return Error(403,"forbidden");
        if (!Ids.IsV7(input.Id) || input.Reason?.Trim() is not {Length:>=10 and <=500} reason || reason.Any(char.IsControl))
            return Error(422,"invalid_alert_retry");
        var records=Rows<AlertRecord>(store);
        var prior=await records.SingleOrDefaultAsync(x=>x.Id==input.Id,Ct);
        if (prior!=null) return prior.RetryOf==id && prior.ActorId==db.Scope.ActorId && prior.Reason==reason
            ? Results.Ok(new {prior.Id}) : Error(409,"alert_retry_conflict");
        var source=await records.SingleOrDefaultAsync(x=>x.Id==id,Ct);
        if (source==null) return Missing();
        if (source.JobId==null || source.RetryOf!=null || source.Recipient==null ||
            await records.AnyAsync(x=>x.RetryOf==id || (x.Kind==source.Kind && x.Recipient==source.Recipient &&
                x.CreatedAt>source.CreatedAt),Ct)) return Error(409,"alert_retry_conflict");
        var target=AlertTarget(store);
        if (target==null) return Error(409,"alert_target_unavailable");
        var policy=await FiscalPreferences.Load(db,target,Ct);
        if (!policy.Valid(target) || !policy.Recipients.Contains(source.Recipient) || !policy.Includes(source.Kind))
            return Error(409,"alert_retry_blocked");
        if (!await db.Set<PendingMail>().AnyAsync(x=>x.Id==source.JobId && x.SentAt==null && x.Attempts>=6,Ct))
            return Error(409,"alert_retry_conflict");
        var notice=new FiscalNotice(Tenant,CompanyId,store,source.Kind,source.Occurrences,source.CreatedAt);
        var message=new MailMessageData(source.Recipient,"fiscal_alert",null,Alert:notice);
        var protector=http.RequestServices.GetRequiredService<MailProtection>().Protector;
        var job=new PendingMail {Payload=protector.Protect(JsonSerializer.Serialize(message))};
        db.Add(job);
        db.Add(new AlertRecord {TenantId=Tenant,CompanyId=CompanyId,StoreId=store,Id=input.Id,
            ActorId=db.Scope.ActorId,CreatedAt=DateTime.UtcNow,Kind=source.Kind,Recipient=source.Recipient,
            Occurrences=source.Occurrences,JobId=job.Id,RetryOf=id,Reason=reason});
        return Results.Json(new {input.Id},statusCode:202);
    }
}
