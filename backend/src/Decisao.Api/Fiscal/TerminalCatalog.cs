using System.Text.Json;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Decisao.Nfce;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalDocumentsService
{
    // Same scenario, default package, GTIN preference and effective version as counter sales.
    /// <summary>Prepares the product and tax data needed for offline issuance.</summary>
    internal async Task<IResult> TerminalCatalog(Guid store, Guid[] ids)
    {
        if (await Check(store,"read") is { } failure) return failure;
        if (!can("sales.offline") || !can("products.read") || !can("fiscal.issue")) return Error(403,"forbidden");
        if (ids.Length is 0 or > 250) return Error(422,"invalid_products");
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer?.State != "SP") return Error(422,"invalid_offline_issuer");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,Regions.Zone("SP",issuer.Municipality)));
        // Limits catalog input to active records for this scope.
        IQueryable<T> Active<T>() where T : CatalogRow => db.Set<T>().Where(x =>
            x.TenantId == Tenant && x.CompanyId == CompanyId && !x.Deleted);
        var barcodes = Active<Barcode>();
        var products = await (from p in Active<Product>()
            join v in Active<Variant>() on p.Id equals v.ProductId
            join b in Active<Package>() on v.Id equals b.VariantId
            join u in Active<Unit>() on b.UnitId equals u.Id
            where ids.Contains(p.Id) && p.Active && p.Kind != "service" && v.Active && v.IsDefault &&
                b.IsBase && b.Sale && b.Factor == 1 && p.Ncm != null
            select new { p.Id,p.Name,v.Sku,Unit = u.Code,p.Ncm,p.Cest,p.Origin,
                Barcode = barcodes.Where(x => x.PackageId == b.Id).OrderByDescending(x => x.Primary)
                    .ThenBy(x => x.Id).Select(x => x.Code).FirstOrDefault() }).ToArrayAsync(Ct);
        // Builds the tax classification selector for a product.
        string Selector(string ncm,int origin,string? cest) => JsonSerializer.Serialize(
            new Scenario(issuer.Regime,"SP","SP","sale","consumer",ncm,origin,cest,null),Wire);
        var selectors = products.Select(p => Selector(p.Ncm!,p.Origin,p.Cest)).Distinct().ToArray();
        var rules = (await Rows<RuleVersion>(store).Where(x => selectors.Contains(x.Selector) && x.ValidFrom <= date)
            .OrderByDescending(x => x.ValidFrom).ToArrayAsync(Ct)).DistinctBy(x => x.Selector)
            .Where(x => x.ValidUntil == null || x.ValidUntil > date)
            .ToDictionary(x => x.Selector,x => JsonSerializer.Deserialize<TaxPolicy>(x.Policy,Wire)!);
        var items = new Dictionary<Guid,RetailItem>();
        foreach (var p in products)
        {
            if (!rules.TryGetValue(Selector(p.Ncm!,p.Origin,p.Cest),out var policy) ||
                policy.Cfop is not ['5',_,_,_] || policy.Components.Length != 3 ||
                policy.Components.Any(x => x.Rate != 0 || x.Reduction != 0)) continue;
            // Extracts the applicable code for one tax from the selected policy.
            string? Code(string tax) => policy.Components.SingleOrDefault(x => x.Tax == tax)?.Code;
            if (Code("icms") is not ("102" or "103" or "300" or "400") ||
                Code("pis") is not ['0',>= '4' and <= '9'] || Code("cofins") is not ['0',>= '4' and <= '9']) continue;
            items.Add(p.Id,new(p.Name,p.Sku,p.Unit,p.Barcode,p.Ncm!,p.Cest,p.Origin,policy.Cfop,
                Code("icms")!,Code("pis")!,Code("cofins")!,0,0,0));
        }
        return Results.Ok(new { date,issuer.Revision,items });
    }
}
