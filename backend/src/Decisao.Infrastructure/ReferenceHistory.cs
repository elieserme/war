using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure.References;

public sealed record ReferenceEvent(DateTimeOffset At, string Kind, int Revision, int Added, int Changed,
    int Missing, int ExpiringCest, int ProductCount, string[] Skus)
{
    /// <summary>Captures a reference publication in the monitoring history.</summary>
    public static ReferenceEvent Saved(DateTimeOffset at, ReferenceCatalog catalog) =>
        new(at,"saved",catalog.Revision,0,0,0,0,0,[]);
}

public sealed record ReferenceTarget(Guid TenantId, Guid CompanyId, Guid StoreId);

public static class ReferenceHistory
{
    public const string Column = "ClassificationHistory";
    /// <summary>Restores recorded reference events from JSON.</summary>
    public static ReferenceEvent[] Read(string? json) =>
        json == null ? [] : JsonSerializer.Deserialize<ReferenceEvent[]>(json)!;

    /// <summary>Adds an event to the issuer's reference history.</summary>
    public static void Append(AppDbContext db, Issuer issuer, ReferenceEvent item)
    {
        var column = db.Entry(issuer).Property<string?>(Column);
        column.CurrentValue = JsonSerializer.Serialize(Read(column.CurrentValue).Prepend(item).Take(60).ToArray());
    }

    /// <summary>Resolves the local reporting day of a reference check.</summary>
    public static DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeBySystemTimeZoneId(at.UtcDateTime,"America/Sao_Paulo"));

    /// <summary>Determines whether another reference scan is due.</summary>
    public static bool Due(ReferenceEvent[] history, DateTimeOffset now)
    {
        var last = history.FirstOrDefault(x => x.Kind != "saved");
        return last == null || Day(last.At) < Day(now) ||
            (last.Kind == "unavailable" && now - last.At >= TimeSpan.FromHours(1));
    }

    /// <summary>Compares catalog states and identifies the affected classification codes.</summary>
    public static (ReferenceEvent Item, HashSet<string> Codes, TaxReference[] Links) Analyze(
        ReferenceCatalog catalog, TaxReference[]? feed, DateTimeOffset now)
    {
        var day = Day(now);
        // Selects entries effective on the comparison day.
        bool Active(TaxReference x) => x.From <= day && (x.Until == null || x.Until >= day);
        var horizon = day.AddDays(30);
        var links = catalog.Entries.Where(x => x.Cest != null && x.From <= day)
            .GroupBy(x => (x.Ncm,x.Cest)).Select(g => g.MaxBy(x => x.From)!)
            .Where(x => x.Until <= horizon).ToArray();
        var item = new ReferenceEvent(now,"unavailable",catalog.Revision,0,0,0,links.Length,0,[]);
        var codes = new HashSet<string>();
        if (feed is not { Length: > 0 } || feed.Any(x => x.Cest != null || !Active(x)) ||
            !new ReferenceCatalog(0,false,feed).Valid()) return (item,codes,links);
        var current = catalog.Entries.Where(x => x.Cest == null && Active(x)).ToDictionary(x => x.Ncm);
        int added = 0, changed = 0;
        foreach (var row in feed)
        {
            if (!current.Remove(row.Ncm,out var old)) added++;
            else if (old != row) changed++;
            else continue;
            codes.Add(row.Ncm);
        }
        codes.UnionWith(current.Keys);
        return (item with { Kind = "checked", Added = added, Changed = changed, Missing = current.Count },codes,links);
    }

    /// <summary>Records a scoped reference check without duplicating the day's result.</summary>
    public static Task<bool> Scan(CompanySession session, ReferenceTarget target, Guid worker,
        TaxReference[]? feed, DateTimeOffset now, CancellationToken ct)
    {
        var scope = new CompanyScope(target.TenantId,target.CompanyId,worker,Ids.New());
        return session.RunAsync(scope,async (db,token) =>
        {
            var key = $"fiscal:{scope.TenantId}:{scope.CompanyId}:{target.StoreId}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))",token);
            var issuer = await db.Set<Issuer>().AsTracking().SingleOrDefaultAsync(x =>
                x.TenantId == scope.TenantId && x.CompanyId == scope.CompanyId && x.StoreId == target.StoreId,token);
            if (issuer == null) throw new InvalidOperationException("Missing reference issuer.");
            if (!Due(Read(db.Entry(issuer).Property<string?>(Column).CurrentValue),now)) return false;
            var json = db.Entry(issuer).Property<string?>("ClassificationReferences").CurrentValue;
            var catalog = json == null ? new ReferenceCatalog(0,false,[]) : JsonSerializer.Deserialize<ReferenceCatalog>(json)!;
            var (item,codes,links) = Analyze(catalog,feed,now);
            var ncm = codes.ToArray();
            var cest = links.Select(x => x.Cest!).Distinct().ToArray();
            var byCest = links.ToLookup(x => x.Cest);
            var products = db.Set<Product>().AsNoTracking().Where(x => x.TenantId == scope.TenantId &&
                x.CompanyId == scope.CompanyId && x.Active && !x.Deleted && x.Kind == "product" &&
                ((x.Ncm != null && ncm.Contains(x.Ncm)) || (x.Cest != null && cest.Contains(x.Cest))))
                .OrderBy(x => x.Sku).Select(x => new { x.Sku,x.Ncm,x.Cest });
            int count = 0;
            var sample = new List<string>();
            await foreach (var product in products.AsAsyncEnumerable().WithCancellation(token))
            {
                if (product.Ncm == null || (!codes.Contains(product.Ncm) &&
                    !byCest[product.Cest].Any(x => product.Ncm.StartsWith(x.Ncm,StringComparison.Ordinal)))) continue;
                count++;
                if (sample.Count < 20) sample.Add(product.Sku);
            }
            Append(db,issuer,item with { ProductCount = count, Skus = sample.ToArray() });
            return true;
        },ct);
    }
}
