using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record TaxPolicy(Scenario Scenario, DateOnly ValidFrom, DateOnly? ValidUntil, string Reference,
    string? Cfop, Component[] Components);
internal sealed record Assessment(Guid Id, DateOnly Competence, string Operation, string Destination,
    string Recipient, Guid ProductId, ItemAmounts Amounts, Guid? VariantId = null, string? Municipality = null);

internal sealed partial class FiscalService
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    /// <summary>Requires the exact number of ASCII digits for a fiscal code.</summary>
    private static bool Digits(string? s, int count) => s?.Length == count && s.All(char.IsAsciiDigit);
    /// <summary>Checks the supported operation, regime and jurisdiction combination.</summary>
    private static bool ValidContext(string operation,string destination,string recipient,string? municipality) =>
        Cnpj.States.Contains(destination) && (recipient is "consumer" or "taxpayer" || operation == "sale" && recipient == "exempt") &&
        (operation == "sale" && municipality == null || operation == "service" && Digits(municipality,7));

    /// <summary>Checks a tax component's code and rate constraints.</summary>
    private static bool ValidComponent(Component c, bool service)
    {
        if (c == null || c.Rate is < 0 or > 100 || c.Reduction is < 0 or > 100 ||
            decimal.Round(c.Rate,6) != c.Rate || decimal.Round(c.Reduction,6) != c.Reduction ||
            service && c.IncludeFreight || string.IsNullOrWhiteSpace(c.Code) || c.Code.Length > 20) return false;
        if (c.Tax is "ibs_state" or "ibs_city" or "cbs")
            return Digits(c.Code,3) && Digits(c.TaxClass,6);
        if (c.TaxClass != null) return false;
        return c.Tax switch
        {
            "icms" => !service && Digits(c.Code,3),
            "ipi" => !service && Digits(c.Code,2),
            "pis" or "cofins" => Digits(c.Code,2),
            "iss" => service,
            _ => false
        };
    }

    /// <summary>Validates the complete rule before publication.</summary>
    private static bool ValidRule(TaxPolicy input, Issuer issuer)
    {
        var s = input.Scenario;
        if (s == null || s.Regime != issuer.Regime || s.State != issuer.State ||
            !ValidContext(s.Operation,s.Destination,s.Recipient,s.Municipality) ||
            input.ValidFrom == default || input.ValidUntil <= input.ValidFrom ||
            string.IsNullOrWhiteSpace(input.Reference) || input.Reference.Length > 500 ||
            input.Components is not { Length: > 0 and <= 8 }) return false;
        var service = s.Operation == "service";
        if (service)
        {
            if (s.Origin != null || s.Cest != null || input.Cfop != null ||
                string.IsNullOrWhiteSpace(s.Classification) || s.Classification.Length > 32) return false;
        }
        else if (!Digits(s.Classification,8) || s.Origin is not (>= 0 and <= 8) ||
            s.Cest != null && !Digits(s.Cest,7) || !Digits(input.Cfop,4) ||
            input.Cfop![0] != (s.State == s.Destination ? '5' : '6')) return false;
        return input.Components.All(c => ValidComponent(c,service)) &&
            input.Components.Select(c => c.Tax).Distinct().Count() == input.Components.Length;
    }

    /// <summary>Builds a human-readable description of the fiscal rule.</summary>
    private static object Describe(RuleVersion r) => new { r.Id, r.Version,
        policy = JsonSerializer.Deserialize<TaxPolicy>(r.Policy,Wire) };

    /// <summary>Publishes a versioned rule for the selected establishment.</summary>
    internal async Task<IResult> Publish(Guid store, TaxPolicy input, int? expectedVersion = null)
    {
        if (await Check(store,"manage") is { } error) return error;
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null) return Missing();
        if (!ValidRule(input,issuer)) return Error(422,"invalid_tax_rule");
        var selector = JsonSerializer.Serialize(input.Scenario,Wire);
        var latest = await Rows<RuleVersion>(store).Where(x => x.Selector == selector)
            .OrderByDescending(x => x.ValidFrom).FirstOrDefaultAsync(Ct);
        if (expectedVersion.HasValue && expectedVersion.Value != (latest?.Version ?? 0))
            return Error(409,"stale_tax_rule");
        if (latest != null && (input.ValidFrom <= latest.ValidFrom || input.ValidFrom < latest.ValidUntil))
            return Error(409,"tax_period_conflict");
        var rule = new RuleVersion { TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
            Selector = selector, ValidFrom = input.ValidFrom, ValidUntil = input.ValidUntil,
            Version = (latest?.Version ?? 0) + 1, Policy = JsonSerializer.Serialize(input,Wire) };
        db.Add(rule);
        return Results.Json(Describe(rule),statusCode:201);
    }

    /// <summary>Lists the fiscal rules available in this establishment.</summary>
    internal async Task<IResult> Rules(Guid store)
    {
        if (await Check(store,"read") is { } error) return error;
        var rules = await Rows<RuleVersion>(store).OrderByDescending(x => x.ValidFrom).ThenBy(x => x.Id).ToArrayAsync(Ct);
        return Results.Ok(rules.Select(Describe).ToArray());
    }
}
