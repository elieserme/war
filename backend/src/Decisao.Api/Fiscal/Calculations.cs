using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalTaxService
{
    /// <summary>Returns an unresolved assessment with the blocking code and field.</summary>
    private static IResult Pending(Assessment a, string code, string field) =>
        Results.Json(new { code, field, a.Id, a.ProductId },statusCode:422);

    /// <summary>Captures the calculation inputs and selected rule for later inspection.</summary>
    internal async Task<IResult> History(Guid store, Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var item = await Rows<CalculationItem>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
        return item == null ? Missing() : Results.Content(item.Snapshot,"application/json");
    }

    /// <summary>Evaluates an assessment and optionally stores its result.</summary>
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

    /// <summary>Compares the same tax context across two dates.</summary>
    internal async Task<IResult> CompareTax(Guid store, Assessment a, DateOnly compareTo)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!Ids.IsV7(a.Id)) return Pending(a,"invalid_item","id");
        if (compareTo <= a.Competence) return Pending(a,"invalid_item","compareTo");
        http.Response.Headers.CacheControl = "private, no-store";
        var (snapshot, failure) = await Compute(store,a,save:false,compareTo:compareTo);
        return failure ?? Results.Content(snapshot,"application/json");
    }

    /// <summary>Builds the before and after view of the tax result.</summary>
    private static string Comparison(Assessment a, DateOnly target, RuleVersion first, RuleVersion second,
        Breakdown[] before, Breakdown[] after)
    {
        var changes = ComponentChanges(before,after);
        return JsonSerializer.Serialize(new { simulation = true, input = a, compareTo = target,
            beforeRule = Describe(first), afterRule = Describe(second), changes },Wire);
    }

    /// <summary>Identifies changes to individual taxes between results.</summary>
    private static object ComponentChanges(Breakdown[] before, Breakdown[] after)
    {
        var left = before.ToDictionary(x => x.Tax);
        var right = after.ToDictionary(x => x.Tax);
        return left.Keys.Union(right.Keys).Order(StringComparer.Ordinal).Select(tax =>
        {
            var previous = left.GetValueOrDefault(tax);
            var current = right.GetValueOrDefault(tax);
            return new { tax, before = previous, after = current,
                status = previous == null ? "added" : current == null ? "removed" :
                    previous == current ? "unchanged" : "changed",
                basisDelta = current?.Basis - previous?.Basis,
                amountDelta = current?.Amount - previous?.Amount };
        });
    }

    /// <summary>Resolves the effective rule and computes the assessment.</summary>
    internal async Task<(string? Snapshot, IResult? Failure)> Compute(Guid store, Assessment a, bool save = true,
        DateOnly? compareTo = null)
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
        // Selects the most recent eligible rule revisions as of the requested day.
        IQueryable<RuleVersion> Latest(DateOnly day) => Rows<RuleVersion>(store)
            .Where(x => x.Selector == key && x.ValidFrom <= day)
            .OrderByDescending(x => x.ValidFrom).Take(1);
        // Resolve both versions in one statement so concurrent publication cannot split the comparison.
        var query = Latest(a.Competence);
        if (compareTo.HasValue) query = query.Concat(Latest(compareTo.Value));
        var versions = await query.ToListAsync(Ct);
        var rule = versions.Where(x => x.ValidFrom <= a.Competence).MaxBy(x => x.ValidFrom);
        if (rule == null || rule.ValidUntil <= a.Competence) return (null,Pending(a,"tax_rule_missing","scenario"));
        var policy = JsonSerializer.Deserialize<TaxPolicy>(rule.Policy,Wire)!;
        if (a.Amounts.Other != 0 && policy.Components.Any(c => c.IncludeOther == null))
            return (null,Pending(a,"tax_rule_incomplete","includeOther"));
        var results = policy.Components.Select(c => TaxCalculator.Evaluate(a.Amounts,c)).ToArray();
        if (compareTo is { } target)
        {
            var next = versions.MaxBy(x => x.ValidFrom)!;
            if (next.ValidUntil <= target) return (null,Pending(a,"tax_rule_missing","compareTo"));
            var components = JsonSerializer.Deserialize<TaxPolicy>(next.Policy,Wire)!.Components;
            if (a.Amounts.Other != 0 && components.Any(c => c.IncludeOther == null))
                return (null,Pending(a,"tax_rule_incomplete","includeOther"));
            var after = components.Select(c => TaxCalculator.Evaluate(a.Amounts,c)).ToArray();
            return (Comparison(a,target,rule,next,results,after),null);
        }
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
