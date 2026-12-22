using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure.References;

// One index for the full catalog. A CEST may match more than one NCM prefix.
internal sealed class CoverageReferences
{
    private readonly bool enabled;
    private readonly HashSet<(string Ncm,string? Cest)> active = [];
    private readonly HashSet<(string Ncm,string? Cest)> expired = [];

    /// <summary>Indexes the reference catalog for the assessment date.</summary>
    internal CoverageReferences(ReferenceCatalog catalog,DateOnly day)
    {
        enabled = catalog.Enforce;
        if (!enabled) return;
        foreach (var row in catalog.Entries)
        {
            if (row.From > day) continue;
            var target = row.Until < day ? expired : active;
            target.Add((row.Ncm,row.Cest));
        }
    }

    /// <summary>Identifies inconsistencies between a product's NCM and CEST.</summary>
    internal string? Check(string? ncm,string? cest)
    {
        if (!enabled || ncm is not { Length: 8 } || !ncm.All(char.IsAsciiDigit)) return null;
        // Checks the requested classification pair against the selected index.
        bool Matches(HashSet<(string Ncm,string? Cest)> index)
        {
            if (cest == null) return false;
            for (int length=8;length>=2;length--)
                if (index.Contains((ncm[..length],cest))) return true;
            return false;
        }
        var validNcm = active.Contains((ncm,null));
        if (!validNcm && expired.Contains((ncm,null))) return "ncm_expired";
        if (cest != null && !Matches(active))
            return Matches(expired) ? "cest_expired" : "cest_unmatched";
        return validNcm ? null : "ncm_unmatched";
    }
}

public static class CoverageEngine
{
    public sealed record Item(Guid Id,uint Version,string Name,string Sku,string? Ncm,string? Cest,int Origin);
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    /// <summary>Requires the expected number of ASCII digits in a classification code.</summary>
    private static bool Digits(string? value,int length) => value?.Length == length && value.All(char.IsAsciiDigit);
    private sealed record TaxRuleWindow(DateOnly Start, DateOnly? End);
    public sealed record CoverageStatus(string Status, DateOnly? MissingFrom = null,
        DateOnly? MissingThrough = null, DateOnly? NextStart = null, DateOnly? ExpiresOn = null, Guid? LatestId = null);

    // Versions are ordered by start. A successor permanently replaces an open predecessor.
    /// <summary>Finds gaps in coverage across the entire interval, including between revisions.</summary>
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


    /// <summary>Streams products with their coverage diagnosis and supporting reference information.</summary>
    public static async IAsyncEnumerable<(Item Product,CoverageStatus Result,string? Reference,string Level)> Evaluate(
        AppDbContext db,Issuer issuer,ReferenceCatalog references,DateOnly from,DateOnly to,string destination,
        string recipient,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var index = new CoverageReferences(references,to);
        var rules = await db.Set<RuleVersion>().Where(r => r.TenantId == issuer.TenantId && r.CompanyId == issuer.CompanyId && r.StoreId == issuer.StoreId).OrderBy(r => r.ValidFrom)
            .Select(r => new { r.Id,r.Selector,r.ValidFrom,r.ValidUntil }).ToListAsync(ct);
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

        // Combines product prerequisites with the applicable classification and tax rule windows.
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

        var catalog = db.Set<Product>().Where(p => p.TenantId == issuer.TenantId && p.CompanyId == issuer.CompanyId &&
            p.Active && !p.Deleted && p.Kind == "product").OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new {
                p.Id,p.Version,p.Name,p.Sku,p.Ncm,p.Cest,p.Origin,
                UnitActive = db.Set<Unit>().Any(u => u.TenantId == issuer.TenantId && u.CompanyId == issuer.CompanyId && u.Id == p.UnitId && !u.Deleted),
                HasVariant = db.Set<Variant>().Any(v => v.TenantId == issuer.TenantId && v.CompanyId == issuer.CompanyId &&
                    v.ProductId == p.Id && v.IsDefault && v.Active && !v.Deleted)
            });

        await foreach (var product in catalog.AsAsyncEnumerable().WithCancellation(ct))
        {
            var result = Diagnose(product.Ncm,product.Cest,product.Origin,product.UnitActive,product.HasVariant);
            var reference = index.Check(product.Ncm,product.Cest);
            var level = result.Status != "covered" || reference != null ? "critical" :
                result.ExpiresOn != null ? "attention" : "regular";
            yield return (new Item(product.Id,product.Version,product.Name,product.Sku,product.Ncm,product.Cest,product.Origin),
                result,reference,level);
        }
    }
}
