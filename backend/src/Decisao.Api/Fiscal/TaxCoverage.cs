using Decisao.Infrastructure.References;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalReferencesService
{
    /// <summary>Evaluates product classification and rule coverage over the requested range.</summary>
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
        var history = ReferenceHistory.Read(await Rows<Issuer>(store)
            .Select(x => EF.Property<string?>(x,ReferenceHistory.Column)).SingleOrDefaultAsync(Ct));
        var evolution = history.Where(x => x.Kind == "checked").Take(7).Reverse()
            .Select(x => new { x.At,x.ProductCount,x.Revision }).ToArray();
        var severity = new Dictionary<string,int> { ["critical"]=0, ["attention"]=0, ["regular"]=0 };
        int referenceIssues = 0, referenceExpired = 0;
        const int size = 25;
        var counts = new Dictionary<string,int>();
        var items = new List<object>();
        var matched = 0;
        var expiring = 0;
        var latestIds = new HashSet<Guid>();
        await foreach (var (product,result,reference,level) in CoverageEngine.Evaluate(
            db,issuer,references,from,to,destination,recipient,Ct))
        {
            counts[result.Status] = counts.GetValueOrDefault(result.Status)+1;
            if (result.ExpiresOn != null) expiring++;
            var expired = reference is "ncm_expired" or "cest_expired";
            if (reference != null) referenceIssues++;
            if (expired) referenceExpired++;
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
            rules = latest.Select(FiscalTaxService.Describe),total,covered,percent,counts,matched,items,more = matched > (page+1)*size });
    }
}
