using System.Text.Json.Serialization;
using Decisao.Api.Commercial;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record ClassificationFix(uint ProductVersion, string Ncm, [property: JsonRequired] string? Cest,
    [property: JsonRequired] short Origin);
internal sealed record ClassificationChange(Guid ProductId, ClassificationFix Classification);
internal sealed record AssistedRule(uint ProductVersion, [property: JsonRequired] int ExpectedVersion, TaxPolicy Policy);

internal sealed partial class FiscalReferencesService
{
    /// <summary>Checks the supported classification format before applying edits.</summary>
    private static bool ValidClassification(ClassificationFix input) =>
        Digits(input.Ncm,8) && (input.Cest == null || Digits(input.Cest,7)) && input.Origin is >= 0 and <= 8;

    /// <summary>Limits corrections to products the operator can change.</summary>
    private IQueryable<Product> EditableProducts() => db.Set<Product>().AsTracking().Where(x =>
        x.TenantId == Tenant && x.CompanyId == CompanyId && x.Active && !x.Deleted && x.Kind == "product");

    /// <summary>Resolves the product version targeted by the correction.</summary>
    private async Task<Product?> CorrectionProduct(Guid id)
    {
        await CommercialService.LockCompany(db,CompanyId,Ct);
        return await EditableProducts().SingleOrDefaultAsync(x => x.Id == id,Ct);
    }

    /// <summary>Applies one reviewed product classification change.</summary>
    internal async Task<IResult> CorrectClassification(Guid store, Guid id, ClassificationFix input)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("products.update")) return Error(403,"forbidden");
        if (!ValidClassification(input))
            return Error(422,"invalid_classification");
        var product = await CorrectionProduct(id);
        if (product == null) return Missing();
        if (product.Version != input.ProductVersion) return Error(409,"stale_product");
        if ((await References(store)).Problem(input.Ncm,input.Cest,ReferenceDay()) is { } problem) return Error(422,problem);
        ApplyClassification(product,input);
        return Results.Ok(new { product.Id,product.Ncm,product.Cest,product.Origin });
    }

    /// <summary>Writes validated classification fields to the selected product.</summary>
    private static void ApplyClassification(Product product, ClassificationFix input)
    {
        product.Ncm = input.Ncm;
        product.Cest = input.Cest;
        product.Origin = input.Origin;
    }

    /// <summary>Rechecks the submitted product versions before committing the batch.</summary>
    internal async Task<IResult> CorrectClassifications(Guid store, ClassificationChange[] input)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("products.read") || !can("products.update")) return Error(403,"forbidden");
        if (input is not { Length: >= 1 and <= 100 } ||
            input.Any(x => x == null || x.ProductId == Guid.Empty || x.Classification == null ||
                !ValidClassification(x.Classification)))
            return Error(422,"invalid_classification_batch");
        var ids = input.Select(x => x.ProductId).ToArray();
        if (ids.Distinct().Count() != ids.Length) return Error(422,"duplicate_product");

        await CommercialService.LockCompany(db,CompanyId,Ct);
        var products = await EditableProducts().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,Ct);
        if (products.Count != ids.Length) return Missing();
        // Check the entire selection before modifying any tracked entity.
        var stale = input.Where(x => products[x.ProductId].Version != x.Classification.ProductVersion)
            .Select(x => x.ProductId).ToArray();
        if (stale.Length != 0)
            return Results.Json(new { code = "stale_product", productIds = stale },statusCode:409);

        var catalog = await References(store);
        var day = ReferenceDay();
        foreach (var change in input)
            if (catalog.Problem(change.Classification.Ncm,change.Classification.Cest,day) is { } problem)
                return Results.Json(new { code = problem, productIds = new[] { change.ProductId } },statusCode:422);

        var updated = 0;
        foreach (var change in input)
        {
            var product = products[change.ProductId];
            var values = change.Classification;
            if (product.Ncm == values.Ncm && product.Cest == values.Cest && product.Origin == values.Origin) continue;
            ApplyClassification(product,values);
            updated++;
        }
        return Results.Ok(new { updated, unchanged = input.Length-updated });
    }

    /// <summary>Publishes a reviewed fiscal rule from a coverage finding.</summary>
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
        return await taxes.Publish(store,input.Policy,input.ExpectedVersion);
    }
}
