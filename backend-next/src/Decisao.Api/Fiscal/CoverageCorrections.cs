using System.Text.Json.Serialization;
using Decisao.Api.Commercial;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record ClassificationFix(uint ProductVersion, string Ncm, [property: JsonRequired] string? Cest,
    [property: JsonRequired] short Origin);
internal sealed record AssistedRule(uint ProductVersion, [property: JsonRequired] int ExpectedVersion, TaxPolicy Policy);

internal sealed partial class FiscalService
{
    private async Task<Product?> CorrectionProduct(Guid id)
    {
        await CatalogService.LockCompany(db,CompanyId,Ct);
        return await db.Set<Product>().AsTracking().SingleOrDefaultAsync(x => x.TenantId == Tenant &&
            x.CompanyId == CompanyId && x.Id == id && x.Active && !x.Deleted && x.Kind == "product",Ct);
    }

    internal async Task<IResult> CorrectClassification(Guid store, Guid id, ClassificationFix input)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("products.update")) return Error(403,"forbidden");
        if (!Digits(input.Ncm,8) || input.Cest != null && !Digits(input.Cest,7) || input.Origin is < 0 or > 8)
            return Error(422,"invalid_classification");
        var product = await CorrectionProduct(id);
        if (product == null) return Missing();
        if (product.Version != input.ProductVersion) return Error(409,"stale_product");
        product.Ncm = input.Ncm;
        product.Cest = input.Cest;
        product.Origin = input.Origin;
        return Results.Ok(new { product.Id,product.Ncm,product.Cest,product.Origin });
    }

    internal async Task<IResult> PublishFromCoverage(Guid store, Guid id, AssistedRule input)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("fiscal.manage")) return Error(403,"forbidden");
        if (input.Policy?.Scenario is not { Operation: "sale" } scenario)
            return Error(422,"invalid_tax_rule");
        var product = await CorrectionProduct(id);
        if (product == null) return Missing();
        if (product.Version != input.ProductVersion || scenario.Classification != product.Ncm ||
            scenario.Cest != product.Cest || scenario.Origin != product.Origin)
            return Error(409,"stale_product");
        return await Publish(store,input.Policy,input.ExpectedVersion);
    }
}
