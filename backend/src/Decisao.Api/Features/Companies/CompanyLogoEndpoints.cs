using Decisao.Api.Common.Http;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Companies;

/// <summary>The logo of the company, in {companyId}/company/logo; the company lives in the global tables</summary>
public static class CompanyLogos
{
    public const string Permission = "company.update";

    public static Task Replace(AppDbContext db, Writes writes, Images images, Caller caller, byte[]? data, CancellationToken ct)
    {
        var company = caller.Company();
        return images.Replace($"{company}/company/logo", data, async key =>
        {
            await using var write = await writes.BeginGlobal(caller.UserId, ct);
            var row = await db.Companies.FromSql($"select * from company where id = {company} for update").FirstAsync(ct);
            var previous = row.LogoPath;
            row.LogoPath = key;
            await write.Commit(ct);
            return previous;
        }, ct);
    }
}

/// <summary>PUT /v1/companies/current/logo (multipart, field file): the company with the new logo</summary>
public sealed class PutCompanyLogo(AppDbContext db, Writes writes, Images images, TokenIssuer issuer) : EndpointWithoutRequest<CompanyView>
{
    public override void Configure()
    {
        Put("/v1/companies/current/logo");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        caller.Require(CompanyLogos.Permission);
        images.CheckSize(upload.File.Length);
        await CompanyLogos.Replace(db, writes, images, caller, upload.File, ct);
        var company = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == caller.CompanyId, ct);
        await Send.OkAsync(issuer.View(company), ct);
    }
}

/// <summary>DELETE /v1/companies/current/logo (204)</summary>
public sealed class DeleteCompanyLogo(AppDbContext db, Writes writes, Images images) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/companies/current/logo");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        caller.Require(CompanyLogos.Permission);
        await CompanyLogos.Replace(db, writes, images, caller, null, ct);
        await Send.NoContentAsync(ct);
    }
}
