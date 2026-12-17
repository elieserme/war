using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    private static IResult Pending(Assessment a, string code, string field) =>
        Results.Json(new { code, field, a.Id, a.ProductId },statusCode:422);

    internal async Task<IResult> History(Guid store, Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var item = await Rows<CalculationItem>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
        return item == null ? Missing() : Results.Content(item.Snapshot,"application/json");
    }

    internal async Task<IResult> Calculate(Guid store, Assessment a, bool save)
    {
        if (await Check(store,save ? "issue" : "read") is { } error) return error;
        if (!Ids.IsV7(a.Id)) return Pending(a,"invalid_item","id");
        if (save && await Rows<CalculationItem>(store).SingleOrDefaultAsync(x => x.Id == a.Id,Ct) is { } prior)
            return JsonSerializer.Deserialize<Assessment>(prior.Request,Wire) == a
                ? Results.Content(prior.Snapshot,"application/json") : Error(409,"calculation_conflict");
        var (snapshot, failure) = await Compute(store,a,save);
        if (failure != null) return failure;
        return Results.Content(snapshot,"application/json",statusCode:save ? 201 : 200);
    }

    private async Task<(string? Snapshot, IResult? Failure)> Compute(Guid store, Assessment a, bool save = true)
    {
        if (a.Competence == default) return (null,Pending(a,"invalid_item","competence"));
        if (!ValidContext(a.Operation,a.Destination,a.Recipient,a.Municipality))
            return (null,Pending(a,"unsupported_scenario","operation"));
        if (a.Amounts == null || !TaxCalculator.Valid(a.Amounts) || a.Operation == "service" && (a.Amounts.Freight != 0 || a.Amounts.Other != 0))
            return (null,Pending(a,"invalid_item","amounts"));
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null) return (null,Missing());
        var item = await (from p in db.Set<Product>()
                          join u in db.Set<Unit>() on new { p.TenantId,p.CompanyId,Id = p.UnitId }
                              equals new { u.TenantId,u.CompanyId,u.Id }
                          where p.TenantId == Tenant && p.CompanyId == CompanyId && p.Id == a.ProductId &&
                              !p.Deleted && p.Active && !u.Deleted
                          select new { p.Id,p.Name,p.Sku,p.Kind,p.Ncm,p.Cest,p.Origin,p.ServiceCode,p.UnitId,unit = u.Code })
                          .SingleOrDefaultAsync(Ct);
        if (item == null) return (null,Missing());
        var variant = await db.Set<Variant>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            x.ProductId == a.ProductId && !x.Deleted && x.Active && (a.VariantId == null ? x.IsDefault : x.Id == a.VariantId))
            .Select(x => new { x.Id,x.Sku }).SingleOrDefaultAsync(Ct);
        if (variant == null) return (null,Pending(a,"missing_variant","variantId"));
        var service = item.Kind == "service";
        if (service != (a.Operation == "service")) return (null,Pending(a,"operation_mismatch","operation"));
        if (service && string.IsNullOrWhiteSpace(item.ServiceCode)) return (null,Pending(a,"classification_missing","serviceCode"));
        if (!service && !Digits(item.Ncm,8)) return (null,Pending(a,"classification_missing","ncm"));
        if (!service && item.Origin is < 0 or > 8) return (null,Pending(a,"classification_invalid","origin"));
        var scenario = new Scenario(issuer.Regime,issuer.State,a.Destination,a.Operation,a.Recipient,
            (service ? item.ServiceCode : item.Ncm)!,service ? null : item.Origin,service ? null : item.Cest,a.Municipality);
        var key = JsonSerializer.Serialize(scenario,Wire);
        // Resolve the latest start first. An expired successor must never reactivate its predecessor.
        var rule = await Rows<RuleVersion>(store).Where(x => x.Selector == key && x.ValidFrom <= a.Competence)
            .OrderByDescending(x => x.ValidFrom).FirstOrDefaultAsync(Ct);
        if (rule == null || rule.ValidUntil <= a.Competence) return (null,Pending(a,"tax_rule_missing","scenario"));
        var policy = JsonSerializer.Deserialize<TaxPolicy>(rule.Policy,Wire)!;
        if (a.Amounts.Other != 0 && policy.Components.Any(c => c.IncludeOther == null))
            return (null,Pending(a,"tax_rule_incomplete","includeOther"));
        var results = policy.Components.Select(c => TaxCalculator.Evaluate(a.Amounts,c)).ToArray();
        var snapshot = JsonSerializer.Serialize(new { a.Id, simulation = true, algorithm = a.Amounts.Other == 0 ? TaxCalculator.Algorithm : "ad-valorem-v2",
            issuer = View(issuer), input = a, item, variant, rule = Describe(rule), gross = TaxCalculator.Gross(a.Amounts),
            components = results },Wire);
        if (save)
            db.Add(new CalculationItem { TenantId = Tenant, CompanyId = CompanyId, StoreId = store, Id = a.Id,
                RuleId = rule.Id, ProductId = item.Id, Competence = a.Competence,
                Request = JsonSerializer.Serialize(a,Wire), Snapshot = snapshot });
        return (snapshot,null);
    }
}
