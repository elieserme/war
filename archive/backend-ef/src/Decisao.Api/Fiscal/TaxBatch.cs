using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record BatchSelection(Guid ProductId, decimal Quantity);
internal sealed record BatchInput(DateOnly From, DateOnly To, string Destination, string Recipient,
    bool AllProducts, BatchSelection[] Items);
internal sealed record BatchValue(int Version, Dictionary<string,decimal> Components)
{
    public decimal Amount => Components.Values.Sum();
}

internal sealed record TaxImpact(string Tax, int Retained, int Added, int Removed, decimal Before, decimal After)
{
    // Contributions reconcile to the change in the batch total, including entries and exits.
    public decimal Contribution => After - Before;
}
internal sealed record BatchRow(Guid Id, string Sku, string Name, decimal Quantity, decimal Price,
    BatchValue? Before, BatchValue? After, string? Issue)
{
    public decimal? Delta => After?.Amount - Before?.Amount;
}
internal sealed record BatchResult(DateOnly From, DateOnly To, string Destination, string Recipient,
    Guid StoreId, BatchRow[] Rows, int Covered, decimal Before, decimal After, TaxImpact[] Impacts)
{
    public decimal Delta => After - Before;
}

internal sealed partial class FiscalTaxService
{
    /// <summary>Evaluates the requested tax batch for the establishment.</summary>
    internal async Task<IResult> Batch(Guid store, BatchInput input, string? format, string? revision)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!can("products.read")) return Error(403,"forbidden");
        http.Response.Headers.CacheControl = "private, no-store";
        if (input.From == default || input.To <= input.From || input.Destination == null ||
            !ValidContext("sale",input.Destination,input.Recipient,null) ||
            input.Items == null || input.Items.Length > 1000 || input.AllProducts != (input.Items.Length == 0) ||
            input.Items.Any(i => i == null || i.ProductId == Guid.Empty || !TaxCalculator.Valid(new ItemAmounts(i.Quantity,0,0,0))) ||
            input.Items.Select(i => i.ProductId).Distinct().Count() != input.Items.Length ||
            format is not (null or "pdf" or "xlsx"))
            return Error(422,"invalid_tax_batch");

        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null) return Error(409,"issuer_required");
        var quantities = input.Items.ToDictionary(i => i.ProductId,i => i.Quantity);
        var ids = quantities.Keys.ToArray();
        var catalog = db.Set<Product>().Where(p => p.TenantId == Tenant && p.CompanyId == CompanyId &&
            p.Active && !p.Deleted && p.Kind == "product");
        if (!input.AllProducts) catalog = catalog.Where(p => ids.Contains(p.Id));
        var products = await catalog.OrderBy(p => p.Id).Take(1001).Select(p => new {
            p.Id,p.Name,p.Sku,p.Ncm,p.Cest,p.Origin,p.SalePrice,
            UnitActive = db.Set<Unit>().Any(u => u.TenantId == Tenant && u.CompanyId == CompanyId && u.Id == p.UnitId && !u.Deleted),
            HasVariant = db.Set<Variant>().Any(v => v.TenantId == Tenant && v.CompanyId == CompanyId &&
                v.ProductId == p.Id && v.IsDefault && v.Active && !v.Deleted)
        }).ToArrayAsync(Ct);
        if (!input.AllProducts && products.Length != ids.Length) return Missing();
        if (products.Length > 1000) return Error(422,"batch_too_large");
        if (products.Length == 0) return Error(422,"empty_catalog");

        var selectors = products.ToDictionary(p => p.Id,p => JsonSerializer.Serialize(new Scenario(
            issuer.Regime,issuer.State,input.Destination,"sale",input.Recipient,p.Ncm ?? "",p.Origin,p.Cest,null),Wire));
        var keys = selectors.Values.Distinct().ToArray();
        var versions = Rows<RuleVersion>(store).Where(r => keys.Contains(r.Selector));
        // Selects rule revisions available at the comparison date.
        IQueryable<Guid> Latest(DateOnly day) => versions.Where(r => r.ValidFrom <= day)
            .GroupBy(r => r.Selector).Select(g => g.OrderByDescending(r => r.ValidFrom).First().Id);
        var first = Latest(input.From);
        var last = Latest(input.To);
        var rules = (await versions.Where(r => first.Contains(r.Id) || last.Contains(r.Id)).ToListAsync(Ct))
            .ToLookup(r => r.Selector);

        var rows = products.Select(p =>
        {
            var quantity = quantities.GetValueOrDefault(p.Id,1m);
            var amounts = new ItemAmounts(quantity,p.SalePrice,0,0);
            var issue = !p.UnitActive ? "unit" : !p.HasVariant ? "variant" :
                !Digits(p.Ncm,8) ? "ncm" : p.Origin is < 0 or > 8 ? "origin" :
                !TaxCalculator.Valid(amounts) ? "price" : null;
            // Evaluates an individual batch item under the selected fiscal context.
            BatchValue? Evaluate(DateOnly day)
            {
                if (issue != null) return null;
                var rule = rules[selectors[p.Id]].Where(r => r.ValidFrom <= day).MaxBy(r => r.ValidFrom);
                if (rule == null || rule.ValidUntil <= day) return null;
                var policy = JsonSerializer.Deserialize<TaxPolicy>(rule.Policy,Wire)!;
                return new(rule.Version,policy.Components.OrderBy(c => c.Tax,StringComparer.Ordinal)
                    .ToDictionary(c => c.Tax,c => TaxCalculator.Evaluate(amounts,c).Amount));
            }
            var before = Evaluate(input.From);
            var after = Evaluate(input.To);
            issue ??= before == null ? after == null ? "both" : "first" : after == null ? "second" : null;
            return new BatchRow(p.Id,p.Sku,p.Name,quantity,p.SalePrice,before,after,issue);
        }).ToArray();
        var covered = rows.Where(r => r.Issue == null).ToArray();
        var impacts = covered.SelectMany(r =>
        {
            var left = r.Before!.Components;
            var right = r.After!.Components;
            return left.Keys.Union(right.Keys).Select(tax => new {
                Tax = tax, Before = left.GetValueOrDefault(tax), After = right.GetValueOrDefault(tax),
                Added = !left.ContainsKey(tax), Removed = !right.ContainsKey(tax)
            });
        }).GroupBy(x => x.Tax).OrderBy(g => g.Key,StringComparer.Ordinal)
            .Select(g => new TaxImpact(g.Key,g.Count(x => !x.Added && !x.Removed),g.Count(x => x.Added),
                g.Count(x => x.Removed),g.Sum(x => x.Before),g.Sum(x => x.After))).ToArray();
        var report = new BatchResult(input.From,input.To,input.Destination,input.Recipient,store,rows,
            covered.Length,covered.Sum(r => r.Before!.Amount),covered.Sum(r => r.After!.Amount),impacts);
        var stamp = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(report,Wire)));
        if (format == null) return Results.Ok(new { report, revision = stamp });
        if (revision != stamp) return Error(409,"batch_changed");
        return Results.File(BatchExport.Render(report,format),format == "pdf" ? "application/pdf" :
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"lote-{store}.{format}");
    }
}
