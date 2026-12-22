using System.Text.Json;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

public sealed record FiscalPreferences(int Revision,bool Enabled,string[] Recipients,string MinimumPriority,
    int StartMinute,int EndMinute,string[] Categories,ExpiryWindow[]? ExpiryWindows=null)
{
    internal const string Column="AlertPreferences";
    private static readonly TimeZoneInfo Zone=TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>Restores preferences or derives defaults for the target.</summary>
    internal static FiscalPreferences Read(string? json,FiscalTarget target) =>
        json==null ? new(0,true,[target.Recipient],target.MinimumPriority,0,0,FiscalNotice.Rules.Keys.Where(k=>!ReferenceAlerts.IsCategory(k) && k!=StockExpiry.Kind).ToArray())
        : JsonSerializer.Deserialize<FiscalPreferences>(json)!;

    /// <summary>Loads the saved notification settings for this target.</summary>
    internal static async Task<FiscalPreferences> Load(AppDbContext db,FiscalTarget target,CancellationToken ct)
    {
        var json=await db.Set<Issuer>().Where(i=>i.TenantId==target.TenantId && i.CompanyId==target.CompanyId &&
            i.StoreId==target.StoreId).Select(i=>EF.Property<string>(i,Column)).SingleOrDefaultAsync(ct);
        return Read(json,target);
    }

    /// <summary>Checks configuration values and revision constraints.</summary>
    public bool Valid(FiscalTarget target) => Revision>=0 && MinimumPriority is "warning" or "critical" &&
        StartMinute is >=0 and <1440 && EndMinute is >=0 and <1440 && StartMinute%5==0 && EndMinute%5==0 &&
        Recipients is {Length:>0 and <=10} && Recipients.Distinct(StringComparer.OrdinalIgnoreCase).Count()==Recipients.Length &&
        Recipients.All(r=>target.Allowed.Contains(r)) && Categories is {Length:>0} &&
        Categories.Distinct().Count()==Categories.Length && Categories.All(k=>k!=null && FiscalNotice.Rules.ContainsKey(k)) &&
        StockExpiry.Valid(ExpiryWindows) &&
        (!Enabled || MinimumPriority=="warning" || Categories.Any(k=>FiscalNotice.Rules[k].Critical));

    /// <summary>Checks that notifications and this category are enabled.</summary>
    internal bool Includes(string kind) => Enabled && Categories.Contains(kind) &&
        FiscalNotice.Rules.TryGetValue(kind,out var rule) && (MinimumPriority=="warning" || rule.Critical);

    /// <summary>Tests whether the supplied UTC instant falls in the delivery window.</summary>
    internal bool Open(DateTime utc)
    {
        var local=TimeZoneInfo.ConvertTimeFromUtc(utc,Zone);
        var minute=local.Hour*60+local.Minute;
        return StartMinute==EndMinute || (StartMinute<EndMinute ? minute>=StartMinute && minute<EndMinute :
            minute>=StartMinute || minute<EndMinute);
    }
}
