using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Companies;

/// <summary>
/// The choices of a company that change the rules (02 §11, 04 §3), kept in company.settings
/// (JSONB). A key the company never set takes its default, so a company of before the settings
/// behaves as before.
/// </summary>
/// <param name="MaxDiscountPercentWithoutApproval">Above it, a discount needs sales.discount_override (04 §11.1)</param>
/// <param name="QuoteValidityDays">The validity of a quote, from its issue date</param>
/// <param name="DefaultWarrantyDays">The warranty of a new service order</param>
/// <param name="AllowNegativeStock">An exit larger than the available quantity goes through (04 §11.2); false: 409 insufficient_stock</param>
/// <param name="RequireCashSession">A cash payment needs the operator's open cash session in the store (04 §11.3)</param>
public sealed record CompanySettings(
    [property: Scale(2)] decimal MaxDiscountPercentWithoutApproval,
    int QuoteValidityDays,
    int DefaultWarrantyDays,
    bool AllowNegativeStock,
    bool RequireCashSession)
{
    /// <summary>The values of a company that set nothing (the constants of before the settings)</summary>
    public static readonly CompanySettings Default = new(10m, 15, 90, false, true);

    // A stored value read as System.Text.Json's defaults read it
    private static readonly JsonSerializerOptions Plain = JsonConventions.Defaults();

    /// <summary>Reads the column over the defaults; what does not parse is ignored</summary>
    public static CompanySettings Parse(string? raw)
    {
        var s = Default;
        JsonObject? stored;
        try
        {
            stored = string.IsNullOrEmpty(raw) ? null : JsonNode.Parse(raw) as JsonObject;
        }
        catch (JsonException)
        {
            return s;
        }
        if (stored is null)
        {
            return s;
        }
        T? Of<T>(string key) where T : struct
        {
            try
            {
                return stored[key] is JsonValue v
                    ? v.GetValueKind() == JsonValueKind.String && typeof(T) == typeof(decimal)
                        ? (T)(object)decimal.Parse(v.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture)
                        : v.Deserialize(JsonConventions.Info<T>(Plain))
                    : null;
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or OverflowException)
            {
                return null;
            }
        }
        if (Of<decimal>("maxDiscountPercentWithoutApproval") is >= 0 and <= 100 and var max)
        {
            s = s with { MaxDiscountPercentWithoutApproval = max };
        }
        if (Of<int>("quoteValidityDays") is >= 1 and <= 365 and var quote)
        {
            s = s with { QuoteValidityDays = quote };
        }
        if (Of<int>("defaultWarrantyDays") is >= 0 and <= 3650 and var warranty)
        {
            s = s with { DefaultWarrantyDays = warranty };
        }
        if (Of<bool>("allowNegativeStock") is { } negative)
        {
            s = s with { AllowNegativeStock = negative };
        }
        if (Of<bool>("requireCashSession") is { } cash)
        {
            s = s with { RequireCashSession = cash };
        }
        return s;
    }

    /// <summary>The settings as the column keeps them (the decimal as text, as the Go API)</summary>
    public string Json() => new JsonObject
    {
        ["maxDiscountPercentWithoutApproval"] = MaxDiscountPercentWithoutApproval.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["quoteValidityDays"] = QuoteValidityDays,
        ["defaultWarrantyDays"] = DefaultWarrantyDays,
        ["allowNegativeStock"] = AllowNegativeStock,
        ["requireCashSession"] = RequireCashSession,
    }.ToJsonString();

    /// <summary>The settings of the company (company is a global table, so it reads in any context)</summary>
    public static async Task<CompanySettings> Load(AppDbContext db, string company, CancellationToken ct = default) =>
        Parse((await db.Sql.FirstAll<Domain.Entities.Company>($"t.id = {company}", ct: ct))?.Settings);

    /// <summary>The settings of the company of the write under way</summary>
    public static Task<CompanySettings> Load(AppDbContext db, CancellationToken ct = default) => Load(db, db.CurrentTenantId, ct);
}

// The settings of the company (02 §11, 04 §3): read by any active member, since the clients
// apply them (the discount limit of the POS, the validity of a quote); changed with
// settings.update. A field left out of the PUT keeps its value.

[BodyName("request")]
public sealed class CompanySettingsRequest
{
    public decimal? MaxDiscountPercentWithoutApproval { get; init; }
    public long? QuoteValidityDays { get; init; }
    public long? DefaultWarrantyDays { get; init; }
    public bool? AllowNegativeStock { get; init; }
    public bool? RequireCashSession { get; init; }
}

/// <summary>GET /v1/companies/current/settings</summary>
public sealed class GetCompanySettings(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<CompanySettings>
{
    public override void Configure()
    {
        Get("/v1/companies/current/settings");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var company = caller.Company();
        if (!caller.Access.Active)
        {
            throw Features.Auth.Shared.AuthProblems.Inactive();
        }
        await Send.OkAsync(await CompanySettings.Load(db, company, ct), ct);
    }
}

/// <summary>PUT /v1/companies/current/settings, answered as GET answers it</summary>
public sealed class PutCompanySettings(AppDbContext db, Writes writes, Authenticator authenticator)
    : Endpoint<CompanySettingsRequest, CompanySettings>
{
    public override void Configure()
    {
        Put("/v1/companies/current/settings");
    }

    public override async Task HandleAsync(CompanySettingsRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Require("settings.update");
        var company = caller.Company();
        var errors = new Dictionary<string, List<string>>();
        if (r.MaxDiscountPercentWithoutApproval is { } max && (max < 0 || max > 100 || max != Math.Round(max, 2)))
        {
            errors["maxDiscountPercentWithoutApproval"] = ["Informe um percentual de 0 a 100, com até 2 casas."];
        }
        if (r.QuoteValidityDays is < 1 or > 365)
        {
            errors["quoteValidityDays"] = ["Informe de 1 a 365 dias."];
        }
        if (r.DefaultWarrantyDays is < 0 or > 3650)
        {
            errors["defaultWarrantyDays"] = ["Informe de 0 a 3650 dias."];
        }
        if (errors.Count > 0)
        {
            throw Problem.Validation(errors).ToException();
        }
        CompanySettings settings;
        await using (var write = await writes.Begin(company, caller.UserId, ct))
        {
            var row = (await db.Sql.List<Domain.Entities.Company>(db.Sql.From<Domain.Entities.Company>($"t.id = {company}").Push(" for update"), ct))[0];
            settings = CompanySettings.Parse(row.Settings);
            settings = settings with
            {
                MaxDiscountPercentWithoutApproval = r.MaxDiscountPercentWithoutApproval ?? settings.MaxDiscountPercentWithoutApproval,
                QuoteValidityDays = (int?)r.QuoteValidityDays ?? settings.QuoteValidityDays,
                DefaultWarrantyDays = (int?)r.DefaultWarrantyDays ?? settings.DefaultWarrantyDays,
                AllowNegativeStock = r.AllowNegativeStock ?? settings.AllowNegativeStock,
                RequireCashSession = r.RequireCashSession ?? settings.RequireCashSession,
            };
            row.Settings = settings.Json();
            row.UpdatedAt = Clock.Now();
            row.UpdatedBy = caller.UserId;
            await db.Sql.Update(row, ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(settings, ct);
    }
}
