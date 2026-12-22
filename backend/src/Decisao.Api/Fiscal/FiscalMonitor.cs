using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalMonitoringService
{
    /// <summary>Aggregates fiscal activity for the selected monitoring interval.</summary>
    internal async Task<IResult> Indicators(Guid store,DateOnly from,DateOnly to,string? model)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("sales.read")) return Error(403,"forbidden");
        int days=to.DayNumber-from.DayNumber+1;
        if (days is <1 or >90 || from.Year<2000 || to.Year>9998 || model is not (null or "55" or "65" or "nfse"))
            return Error(422,"invalid_indicator_filter");

        var zone=TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        // Converts a local reporting day into its query boundary.
        DateTime Start(DateOnly day)
        {
            var midnight=day.ToDateTime(TimeOnly.MinValue);
            return TimeZoneInfo.ConvertTimeToUtc(zone.IsInvalidTime(midnight)?midnight.AddHours(1):midnight,zone);
        }
        var start=Start(from);
        var end=Start(to.AddDays(1));
        var now=DateTime.UtcNow;
        var rows=FiscalMonitoring.Rows(db,store,false,can("sales.view_all"),now)
            .Where(r=>r.CreatedAt>=start && r.CreatedAt<end);
        if (model!=null) rows=rows.Where(r=>r.Model==model);
        var counts=await rows.GroupBy(r=>r.LocalDay).Select(g=>new {
            day=g.Key,total=g.Count(),authorized=g.Count(x=>x.State=="authorized"),
            rejected=g.Count(x=>x.State=="rejected"),review=g.Count(x=>x.State=="review"),
            overdue=g.Count(x=>x.Overdue)
        }).ToDictionaryAsync(x=>x.day,Ct);
        var series=Enumerable.Range(0,days).Select(i=>from.AddDays(i)).Select(day=>
            counts.GetValueOrDefault(day) ?? new {day,total=0,authorized=0,rejected=0,review=0,overdue=0});
        http.Response.Headers.CacheControl="private, no-store";
        return Results.Ok(new {asOf=now,series});
    }

    /// <summary>Builds the establishment's fiscal monitoring view.</summary>
    internal async Task<IResult> Monitor(Guid store,string? model,string? filter,Guid? before)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("sales.read")) return Error(403,"forbidden");
        var manage=can("fiscal.manage");
        if (model is not (null or "55" or "65" or "nfse") ||
            filter is not (null or "pending" or "review" or "rejected" or "cancellation" or "cancelled" or
                "authorized" or "overdue" or "repeated" or "mail_overdue" or "mail_repeated" or "mail" or "mail_failed" or "mail_waiting" or "mail_accepted"))
            return Error(422,"invalid_monitor_filter");
        if (!manage && filter?.StartsWith("mail",StringComparison.Ordinal)==true) return Error(403,"forbidden");
        var rows=FiscalMonitoring.Rows(db,store,manage,can("sales.view_all"),DateTime.UtcNow);
        if (model!=null) rows=rows.Where(r=>r.Model==model);
        var totals=await FiscalMonitoring.Totals(rows,manage,Ct);
        rows=filter switch {
            null=>rows,
            "overdue"=>rows.Where(r=>r.Overdue),
            "repeated"=>rows.Where(r=>r.Repeated),
            "mail_overdue"=>rows.Where(r=>r.MailOverdue),
            "mail_repeated"=>rows.Where(r=>r.MailRepeated),
            "pending"=>rows.Where(r=>r.State=="pending" || r.State=="lookup" || r.State=="sending"),
            "cancellation"=>rows.Where(r=>r.Stage=="cancellation"),
            "mail"=>rows.Where(r=>r.Mail!=null),
            "mail_failed"=>rows.Where(r=>r.Mail=="failed"),
            "mail_waiting"=>rows.Where(r=>r.Mail=="pending" || r.Mail=="retry"),
            "mail_accepted"=>rows.Where(r=>r.Mail=="accepted"),
            _=>rows.Where(r=>r.State==filter)
        };
        if (before is Guid cursor) rows=rows.Where(r=>r.Id.CompareTo(cursor)<0);
        var page=await rows.OrderByDescending(r=>r.Id).Take(51).ToArrayAsync(Ct);
        http.Response.Headers.CacheControl="private, no-store";
        return Results.Ok(new {totals,items=page.Take(50),next=page.Length>50?(Guid?)page[49].Id:null});
    }
}
