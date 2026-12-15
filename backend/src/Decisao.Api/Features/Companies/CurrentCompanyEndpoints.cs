using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Companies;

// The company of the token (04 §3): its registration data, read with company.read and edited
// with company.update. The CNPJ is the tenant and is never edited here (a change of CNPJ is a
// new company); the logo has routes of its own (CompanyLogoEndpoints).

public sealed record CompanyDetail(string Id, string Cnpj, string LegalName, string TradeName, string TaxRegime,
    string? StateRegistration, string? MunicipalRegistration, string? Cnae, string? Website, string? Email, string? Phone, string? ZipCode, string? Street, string? Number,
    string? Complement, string? District, string? City, string? CityIbgeCode, string? State, string? LogoUrl,
    string? LogoThumbUrl, DateTime? CreatedAt);

public sealed class CompanyRequest
{
    public string? LegalName { get; set; }
    public string? TradeName { get; set; }
    public string? TaxRegime { get; set; }
    public string? StateRegistration { get; set; }

    /// <summary>The inscrição municipal, of the NFS-e (11 §3)</summary>
    public string? MunicipalRegistration { get; set; }

    /// <summary>The main CNAE, 7 digits (the mask is taken out)</summary>
    public string? Cnae { get; set; }

    /// <summary>The site; without a scheme it gets https://</summary>
    public string? Website { get; set; }

    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? ZipCode { get; set; }
    public string? Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string? City { get; set; }
    public string? CityIbgeCode { get; set; }
    public string? State { get; set; }
}

public sealed class CompanyRequestValidator : Validator<CompanyRequest>
{
    public static readonly string[] TaxRegimes = ["mei", "simples_nacional", "simples_excesso", "lucro_presumido", "lucro_real"];

    public CompanyRequestValidator()
    {
        RuleFor(r => r.LegalName).NotBlank().MaxLength(255);
        RuleFor(r => r.TradeName).NotBlank().MaxLength(255);
        RuleFor(r => r.StateRegistration).MaxLength(255);
        RuleFor(r => r.MunicipalRegistration).MaxLength(50);
        RuleFor(r => r.Cnae).Must(v => CompanyDetails.CnaeOf(v) is null or { Length: 7 })
            .WithMessage("Informe o CNAE com 7 dígitos (4751-2/01).");
        RuleFor(r => r.Website).Must(v => CompanyDetails.SiteOf(v).Ok)
            .WithMessage("Informe um endereço válido (ex.: loja.com.br), com até 255 caracteres.");
        // Checked as it is kept: without the spaces around it (as the Go API)
        RuleFor(r => r.Email).Must(v => string.IsNullOrWhiteSpace(v) || RuleExtensions.IsEmail(v.Trim()))
            .WithMessage(RuleExtensions.EmailMessage).MaxLength(255);
        RuleFor(r => r.Phone).MaxLength(30);
        RuleFor(r => r.ZipCode).MaxLength(8);
        RuleFor(r => r.Street).MaxLength(255);
        RuleFor(r => r.Number).MaxLength(255);
        RuleFor(r => r.Complement).MaxLength(255);
        RuleFor(r => r.District).MaxLength(255);
        RuleFor(r => r.City).MaxLength(255);
        RuleFor(r => r.CityIbgeCode).MaxLength(7);
        RuleFor(r => r.State).MaxLength(2);
        RuleFor(r => r.TaxRegime).Must(t => t is null || TaxRegimes.Contains(t)).WithMessage("Regime tributário inválido.");
    }
}

public static class CompanyDetails
{
    public static async Task<CompanyDetail> Read(AppDbContext db, ImageUrls images, string company, CancellationToken ct)
    {
        var c = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == company, ct)
            ?? throw Common.Problems.Problem.NotFound().ToException();
        return new CompanyDetail(c.Id, c.Id, c.LegalName, c.TradeName, c.TaxRegime, c.StateRegistration, c.MunicipalRegistration,
            c.Cnae, c.Website, c.Email, c.Phone,
            c.ZipCode, c.Street, c.Number, c.Complement, c.District, c.City, c.CityIbgeCode, c.State,
            images.Url(c.LogoPath), images.ThumbnailUrl(c.LogoPath), c.CreatedAt);
    }

    /// <summary>The CNAE without its mask; "" when it is not 7 digits</summary>
    public static string? CnaeOf(string? value)
    {
        if (Trimmed(value) is not { } cnae)
        {
            return null;
        }
        cnae = cnae.Replace(".", "").Replace("-", "").Replace("/", "").Replace(" ", "");
        return cnae.Length == 7 && cnae.All(char.IsAsciiDigit) ? cnae : "";
    }

    /// <summary>
    /// The site with its scheme (https:// when typed without one); not Ok when it is not an
    /// http(s) address with a host name
    /// </summary>
    public static (string? Site, bool Ok) SiteOf(string? value)
    {
        if (Trimmed(value) is not { } site)
        {
            return (null, true);
        }
        if (!site.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !site.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            site = "https://" + site;
        }
        return Uri.TryCreate(site, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Contains('.')
            && uri.UserInfo.Length == 0 && site.Length <= 255 ? (site, true) : (null, false);
    }

    /// <summary>The text without the spaces around it, null when blank</summary>
    public static string? Trimmed(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>GET /v1/companies/current</summary>
public sealed class GetCurrentCompany(AppDbContext db, ImageUrls images, Authenticator authenticator) : EndpointWithoutRequest<CompanyDetail>
{
    public override void Configure()
    {
        Get("/v1/companies/current");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Require("company.read");
        await Send.OkAsync(await CompanyDetails.Read(db, images, caller.Company(), ct), ct);
    }
}

/// <summary>
/// PUT /v1/companies/current: the whole registration (a field left out is emptied), answered as
/// GET answers it
/// </summary>
public sealed class PutCurrentCompany(AppDbContext db, Writes writes, ImageUrls images, Authenticator authenticator)
    : Endpoint<CompanyRequest, CompanyDetail>
{
    public override void Configure()
    {
        Put("/v1/companies/current");
    }

    public override async Task HandleAsync(CompanyRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Require("company.update");
        var company = caller.Company();
        var email = CompanyDetails.Trimmed(r.Email) is { } e ? RuleExtensions.NormalizeEmail(e) : null;
        await using (var write = await writes.Begin(company, caller.UserId, ct))
        {
            var row = await db.Companies.FirstAsync(c => c.Id == company, ct);
            row.LegalName = r.LegalName!.Trim();
            row.TradeName = r.TradeName!.Trim();
            row.TaxRegime = r.TaxRegime ?? "simples_nacional";
            row.StateRegistration = CompanyDetails.Trimmed(r.StateRegistration);
            row.MunicipalRegistration = CompanyDetails.Trimmed(r.MunicipalRegistration);
            row.Cnae = CompanyDetails.CnaeOf(r.Cnae);
            row.Website = CompanyDetails.SiteOf(r.Website).Site;
            row.Email = email;
            row.Phone = CompanyDetails.Trimmed(r.Phone);
            row.ZipCode = CompanyDetails.Trimmed(r.ZipCode);
            row.Street = CompanyDetails.Trimmed(r.Street);
            row.Number = CompanyDetails.Trimmed(r.Number);
            row.Complement = CompanyDetails.Trimmed(r.Complement);
            row.District = CompanyDetails.Trimmed(r.District);
            row.City = CompanyDetails.Trimmed(r.City);
            row.CityIbgeCode = CompanyDetails.Trimmed(r.CityIbgeCode);
            row.State = CompanyDetails.Trimmed(r.State)?.ToUpperInvariant();
            row.UpdatedAt = Clock.Now();
            row.UpdatedBy = caller.UserId;
            await write.Save(ct);
            // The ACBr API has the company as it was: the next fiscal write sends it again (docs/11 §3)
            await db.FiscalSettings.Where(f => f.TenantId == company).ExecuteUpdateAsync(u => u.SetProperty(f => f.AcbrSyncedAt, (DateTime?)null), ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(await CompanyDetails.Read(db, images, company, ct), ct);
    }
}
