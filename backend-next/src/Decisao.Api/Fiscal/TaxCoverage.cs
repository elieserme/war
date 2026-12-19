using Decisao.Infrastructure.References;
using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    private sealed record TaxRuleWindow(DateOnly Start, DateOnly? End);
    private sealed record CoverageStatus(string Status, DateOnly? MissingFrom = null,
        DateOnly? MissingThrough = null, DateOnly? NextStart = null, DateOnly? ExpiresOn = null, Guid? LatestId = null);

    // Versions are ordered by start. A successor permanently replaces an open predecessor.
    private static CoverageStatus CheckWindows(TaxRuleWindow[] windows, DateOnly from, DateOnly to)
    {
        var cursor = from;
        for (var i = 0; i < windows.Length; i++)
        {
            var current = windows[i];
            if (current.Start > cursor)
                return new(i == 0 ? "future" : "gap",cursor,
                    current.Start > to ? to : current.Start.AddDays(-1),current.Start);
            var next = i+1 < windows.Length ? windows[i+1].Start : (DateOnly?)null;
            var end = current.End ?? next;
            if (end == null || end > to) return new("covered");
            if (end > cursor) cursor = end.Value;
        }
        return new("expired",cursor,to);
    }

    internal async Task<IResult> Coverage(Guid store, DateOnly from, DateOnly to, string destination,
        string recipient, string? status, string? q, int page)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!can("products.read")) return Error(403,"forbidden");
        http.Response.Headers.CacheControl = "private, no-store";
        var search = q?.Trim() ?? "";
        if (from == default || to < from || to.DayNumber - from.DayNumber >= 366 ||
            !ValidContext("sale",destination,recipient,null) || search.Length > 150 || page is < 0 or > 1000000 ||
            status is not (null or "pending" or "expiring" or "covered" or "ncm" or "cest" or "origin" or "unit" or "variant"
                or "regular" or "critical" or "attention" or "reference_expired" or "reference_issue"
                or "missing" or "different_cest" or "expired" or "gap" or "future"))
            return Error(422,"invalid_coverage_filter");
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null) return Error(409,"issuer_required");

        var references = await References(store);
        var index = new CoverageReferences(references,to);
        var history = ReferenceHistory.Read(await Rows<Issuer>(store)
            .Select(x => EF.Property<string?>(x,ReferenceHistory.Column)).SingleOrDefaultAsync(Ct));
        var evolution = history.Where(x => x.Kind == "checked").Take(7).Reverse()
            .Select(x => new { x.At,x.ProductCount,x.Revision }).ToArray();
        var severity = new Dictionary<string,int> { ["critical"]=0, ["attention"]=0, ["regular"]=0 };
        int referenceIssues = 0, referenceExpired = 0;
        var rules = await Rows<RuleVersion>(store).OrderBy(r => r.ValidFrom)
            .Select(r => new { r.Id,r.Selector,r.ValidFrom,r.ValidUntil }).ToListAsync(Ct);
        var coverage = new Dictionary<Scenario,CoverageStatus>();
        var classifications = new HashSet<(string,int?)>();
        foreach (var group in rules.GroupBy(r => r.Selector))
        {
            var key = JsonSerializer.Deserialize<Scenario>(group.Key,Wire)!;
            if (key.Operation != "sale" || key.Regime != issuer.Regime || key.State != issuer.State ||
                key.Destination != destination || key.Recipient != recipient) continue;
            classifications.Add((key.Classification,key.Origin));
            var windows = group.Select(r => new TaxRuleWindow(r.ValidFrom,r.ValidUntil)).ToArray();
            var state = CheckWindows(windows,from,to);
            if (state.Status == "covered")
            {
                var horizon = to.AddDays(Math.Min(30,DateOnly.MaxValue.DayNumber-to.DayNumber));
                var upcoming = CheckWindows(windows,from,horizon);
                if (upcoming.MissingFrom != null)
                    state = state with { ExpiresOn = upcoming.MissingFrom, NextStart = upcoming.NextStart };
            }
            coverage[key] = state with { LatestId = group.Last().Id };
        }

        CoverageStatus Diagnose(string? ncm, string? cest, int origin, bool unit, bool variant)
        {
            if (!Digits(ncm,8)) return new("ncm");
            if (cest != null && !Digits(cest,7)) return new("cest");
            if (origin is < 0 or > 8) return new("origin");
            if (!unit) return new("unit");
            if (!variant) return new("variant");
            var key = new Scenario(issuer.Regime,issuer.State,destination,"sale",recipient,ncm!,origin,cest,null);
            if (coverage.TryGetValue(key,out var match)) return match;
            return new(classifications.Contains((ncm!,origin)) ? "different_cest" : "missing",from,to);
        }

        var catalog = db.Set<Product>().Where(p => p.TenantId == Tenant && p.CompanyId == CompanyId &&
            p.Active && !p.Deleted && p.Kind == "product").OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new {
                p.Id,p.Version,p.Name,p.Sku,p.Ncm,p.Cest,p.Origin,
                UnitActive = db.Set<Unit>().Any(u => u.TenantId == Tenant && u.CompanyId == CompanyId && u.Id == p.UnitId && !u.Deleted),
                HasVariant = db.Set<Variant>().Any(v => v.TenantId == Tenant && v.CompanyId == CompanyId &&
                    v.ProductId == p.Id && v.IsDefault && v.Active && !v.Deleted)
            });
        const int size = 25;
        var counts = new Dictionary<string,int>();
        var items = new List<object>();
        var matched = 0;
        var expiring = 0;
        var latestIds = new HashSet<Guid>();
        await foreach (var product in catalog.AsAsyncEnumerable().WithCancellation(Ct))
        {
            var result = Diagnose(product.Ncm,product.Cest,product.Origin,product.UnitActive,product.HasVariant);
            counts[result.Status] = counts.GetValueOrDefault(result.Status)+1;
            if (result.ExpiresOn != null) expiring++;
            var reference = index.Check(product.Ncm,product.Cest);
            var expired = reference is "ncm_expired" or "cest_expired";
            if (reference != null) referenceIssues++;
            if (expired) referenceExpired++;
            var level = result.Status != "covered" || reference != null ? "critical" :
                result.ExpiresOn != null ? "attention" : "regular";
            severity[level]++;
            var include = status switch
            {
                null => true,
                "critical" or "attention" or "regular" => level == status,
                "reference_expired" => expired,
                "reference_issue" => reference != null,
                "expiring" => result.ExpiresOn != null,
                "pending" => result.Status != "covered",
                _ => result.Status == status
            };
            if (!include) continue;
            if (search.Length != 0 && !product.Name.Contains(search,StringComparison.OrdinalIgnoreCase) &&
                !product.Sku.Contains(search,StringComparison.OrdinalIgnoreCase) &&
                product.Ncm?.Contains(search) != true && product.Cest?.Contains(search) != true) continue;
            if (matched++ < page*size || items.Count >= size) continue;
            if (result.LatestId is Guid ruleId && (result.Status == "expired" || result.ExpiresOn != null) && result.NextStart == null) latestIds.Add(ruleId);
            items.Add(new { product.Id,product.Version,product.Name,product.Sku,product.Ncm,product.Cest,product.Origin,
                level,reference,result.Status,result.MissingFrom,result.MissingThrough,result.NextStart,result.ExpiresOn,result.LatestId });
        }
        var total = counts.Values.Sum();
        var covered = counts.GetValueOrDefault("covered");
        decimal? percent = total == 0 ? null : decimal.Round(100m*covered/total,2,MidpointRounding.AwayFromZero);
        var latest = await Rows<RuleVersion>(store).Where(r => latestIds.Contains(r.Id)).ToArrayAsync(Ct);
        return Results.Ok(new { issuer = new { issuer.State,issuer.Regime }, expiring,
            compliance = new { severity,referenceIssues,referenceExpired,references.Enforce,evolution },
            rules = latest.Select(Describe),total,covered,percent,counts,matched,items,more = matched > (page+1)*size });
    }
}
