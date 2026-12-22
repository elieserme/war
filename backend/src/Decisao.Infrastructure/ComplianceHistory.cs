using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure.References;

public sealed record ComplianceDay(DateOnly Day,string State,string Regime,bool Enforce,int Total,int Regular,
    int Attention,int Critical,decimal? Percent,int? Opened,int? Resolved,string[] OpenedSkus,string[] ResolvedSkus);

public sealed record ComplianceHistory(ComplianceDay[] Days,Guid[] CriticalIds)
{
    public const string Column = "ComplianceHistory";
    /// <summary>Restores the compliance history from its persisted representation.</summary>
    public static ComplianceHistory Read(string? json) =>
        json == null ? new([],[]) : JsonSerializer.Deserialize<ComplianceHistory>(json)!;

    /// <summary>Captures the evidence used to explain a compliance result.</summary>
    public static Task<bool> Capture(CompanySession session,ReferenceTarget target,Guid worker,
        DateTimeOffset now,CancellationToken ct)
    {
        var scope = new CompanyScope(target.TenantId,target.CompanyId,worker,Ids.New());
        return session.RunAsync(scope,async (db,token) =>
        {
            var key = $"fiscal:{scope.TenantId}:{scope.CompanyId}:{target.StoreId}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))",token);
            var issuer = await db.Set<Issuer>().AsTracking().SingleAsync(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.StoreId == target.StoreId,token);
            var column = db.Entry(issuer).Property<string?>(Column);
            var history = Read(column.CurrentValue);
            var last = history.Days.LastOrDefault();
            var day = ReferenceHistory.Day(now);
            if (last != null && last.Day >= day) return false;
            var json = db.Entry(issuer).Property<string?>("ClassificationReferences").CurrentValue;
            var references = json == null ? new ReferenceCatalog(0,false,[]) : JsonSerializer.Deserialize<ReferenceCatalog>(json)!;
            var compare = last != null && last.State == issuer.State && last.Regime == issuer.Regime &&
                last.Enforce == references.Enforce;
            var before = history.CriticalIds.ToHashSet();
            var critical = new List<Guid>();
            var openedSkus = new List<string>();
            var resolvedSkus = new List<string>();
            int regular = 0, attention = 0, opened = 0, resolved = 0;
            await foreach (var (product,_,_,level) in CoverageEngine.Evaluate(
                db,issuer,references,day,day,issuer.State,"consumer",token))
            {
                if (level == "critical")
                {
                    critical.Add(product.Id);
                    if (compare && !before.Contains(product.Id) && ++opened <= 20) openedSkus.Add(product.Sku);
                }
                else
                {
                    if (level == "regular") regular++;
                    else attention++;
                    // Only products still present can count as resolved.
                    if (compare && before.Contains(product.Id) && ++resolved <= 20) resolvedSkus.Add(product.Sku);
                }
            }
            var total = regular+attention+critical.Count;
            decimal? percent = total == 0 ? null : decimal.Round(100m*regular/total,2,MidpointRounding.AwayFromZero);
            var point = new ComplianceDay(day,issuer.State,issuer.Regime,references.Enforce,total,regular,attention,
                critical.Count,percent,compare ? opened : null,compare ? resolved : null,openedSkus.ToArray(),resolvedSkus.ToArray());
            column.CurrentValue = JsonSerializer.Serialize(new ComplianceHistory(
                history.Days.Append(point).TakeLast(90).ToArray(),critical.ToArray()));
            return true;
        },ct);
    }
}
