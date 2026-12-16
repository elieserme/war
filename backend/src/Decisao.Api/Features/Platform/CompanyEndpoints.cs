using System.Text.Json.Serialization;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Features.Billing;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Platform;

// The companies of the SaaS, for the operators (docs/10 §4.2): the list with search, one company
// with its members, and the block (docs/10 §3.2). A blocked company has the status suspended:
// nobody enters it (the access of its memberships is inactive, its tokens are no longer issued)
// and its sessions end; unblocking gives it back as it was.

public class PlatformCompanyView
{
    public string Id { get; init; } = "";
    public string Cnpj { get; init; } = "";
    public string TradeName { get; init; } = "";
    public string LegalName { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Email { get; init; }
    public DateTime? CreatedAt { get; init; }
    public DateTime? LastAccessAt { get; init; }
    public DateTime? BlockedAt { get; init; }
    public string? BlockedReason { get; init; }
    public long Members { get; init; }
    public string? Owners { get; init; }
    public string? Plan { get; init; }
    public string? SubscriptionStatus { get; init; }
    public DateTime? TrialEndsAt { get; init; }

    /// <summary>The partner of the company's subscription, or null</summary>
    public CompanyPartner? Partner { get; init; }
}

public sealed record CompanyPartner(Guid Id, string Name, DateTime? Since);

public sealed record CompanyMemberView(Guid UserId, string Name, string Email, string Status, IReadOnlyList<string> Roles,
    DateTime? BlockedAt, DateTime? LastLoginAt);

public sealed class PlatformCompanyDetail : PlatformCompanyView
{
    [JsonPropertyOrder(1)] public long Stores { get; set; }
    [JsonPropertyOrder(2)] public SubscriptionView? Subscription { get; set; }
    [JsonPropertyOrder(3)] public IReadOnlyList<InvoiceView> Invoices { get; set; } = [];
    [JsonPropertyOrder(4)] public IReadOnlyList<CompanyMemberView> Users { get; set; } = [];
}

public static class PlatformCompanies
{
    /// <summary>The pattern of a search: the text with its \ % and _ escaped, between %</summary>
    public static string Like(string text) =>
        "%" + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    /// <summary>The companies of the query as the operators see them, in its order</summary>
    public static async Task<List<T>> Views<T>(AppDbContext db, IQueryable<Domain.Entities.Company> query, CancellationToken ct)
        where T : PlatformCompanyView, new()
    {
        var rows = await (
            from c in query
            join s in db.Subscriptions on c.Id equals s.CompanyId into subscriptions
            from s in subscriptions.DefaultIfEmpty()
            join p in db.Plans on s.PlanId equals p.Id into plans
            from p in plans.DefaultIfEmpty()
            join pp in db.PlatformPartners on s.PartnerId equals pp.Id into partners
            from pp in partners.DefaultIfEmpty()
            select new
            {
                c,
                Members = db.UserCompanies.LongCount(uc => uc.CompanyId == c.Id && uc.Status == "active"),
                Owners = (from uc in db.UserCompanies
                          join u in db.CustomUsers on uc.UserId equals u.Id
                          where uc.CompanyId == c.Id && uc.Status == "active" && uc.Roles.Contains("owner")
                          orderby u.Email
                          select u.Email).ToList(),
                Plan = p == null ? null : p.Name,
                Status = s == null ? null : s.Status,
                TrialEndsAt = s == null ? null : s.TrialEndsAt,
                PartnerId = pp == null ? (Guid?)null : pp.Id,
                PartnerName = pp == null ? null : pp.Name,
                PartnerSince = s == null ? null : s.PartnerSince,
            }).AsNoTracking().ToListAsync(ct);
        return rows.Select(r => new T
        {
            Id = r.c.Id, Cnpj = r.c.Id, TradeName = r.c.TradeName, LegalName = r.c.LegalName, Status = r.c.Status, Email = r.c.Email,
            CreatedAt = r.c.CreatedAt, LastAccessAt = r.c.LastAccessAt, BlockedAt = r.c.BlockedAt, BlockedReason = r.c.BlockedReason,
            Members = r.Members, Owners = r.Owners.Count == 0 ? null : string.Join(", ", r.Owners), Plan = r.Plan,
            SubscriptionStatus = r.Status, TrialEndsAt = r.TrialEndsAt,
            Partner = r.PartnerId is { } partner ? new CompanyPartner(partner, r.PartnerName!, r.PartnerSince) : null,
        }).ToList();
    }

    /// <summary>One company with its stores, subscription, last invoices and members; 404 when it does not exist</summary>
    public static async Task<PlatformCompanyDetail> Detail(AppDbContext db, string id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var view = (await Views<PlatformCompanyDetail>(db, db.Companies.Where(c => c.Id == id), ct)).FirstOrDefault()
            ?? throw Problem.NotFound().ToException();
        view.Stores = await db.Stores.IgnoreQueryFilters().LongCountAsync(s => s.TenantId == id, ct);
        view.Subscription = (await Subscriptions.Load(db, id, false, Clock.Now(), ct))?.View();
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.CompanyId == id && i.Status != "void")
            .OrderByDescending(i => i.PeriodStart).ThenByDescending(i => i.Number).Take(12).ToListAsync(ct);
        view.Invoices = await Billing.Invoices.Views(db, invoices, ct);
        var members = await (
            from uc in db.UserCompanies
            join u in db.CustomUsers on uc.UserId equals u.Id
            where uc.CompanyId == id
            select new { u.Id, u.Name, u.Email, uc.Status, uc.Roles, u.BlockedAt, u.LastLoginAt }).AsNoTracking().ToListAsync(ct);
        view.Users = members
            .OrderBy(m => m.Roles.Contains("owner") ? 0 : 1).ThenBy(m => m.Name, StringComparer.Ordinal)
            .Select(m => new CompanyMemberView(m.Id, m.Name, m.Email, m.Status, m.Roles ?? [], m.BlockedAt, m.LastLoginAt)).ToList();
        db.ChangeTracker.Clear();
        return view;
    }
}

/// <summary>GET /v1/platform/companies?q=&amp;status=&amp;subscription=: the newest first</summary>
public sealed class ListCompanies(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PlatformCompanyView>>
{
    public override void Configure()
    {
        Get("/v1/platform/companies");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var q = parameters.Get("q") ?? "";
        var pattern = PlatformCompanies.Like(q);
        var status = parameters.Get("status") ?? "";
        var subscription = parameters.Get("subscription") ?? "";
        var ofPartner = parameters.Get("partnerId") ?? "";
        // Not an id: no company is of it
        var partner = Guid.TryParse(ofPartner, out var parsed) ? parsed : Guid.Empty;
        var query = db.Companies.Where(c =>
            (q == "" || EF.Functions.ILike(c.TradeName, pattern) || EF.Functions.ILike(c.LegalName, pattern)
                || EF.Functions.ILike(c.Id, pattern) || EF.Functions.ILike(c.Email!, pattern))
            && (status == "" || c.Status == status)
            && (subscription == "" || db.Subscriptions.Any(s => s.CompanyId == c.Id && s.Status == subscription))
            && (ofPartner == "" || db.Subscriptions.Any(s => s.CompanyId == c.Id && s.PartnerId == partner)));
        var total = await query.LongCountAsync(ct);
        var ids = await query.OrderBy(c => c.CreatedAt == null).ThenByDescending(c => c.CreatedAt).ThenBy(c => c.Id)
            .Skip(page * size).Take(size).Select(c => c.Id).ToListAsync(ct);
        var views = await PlatformCompanies.Views<PlatformCompanyView>(db, db.Companies.Where(c => ids.Contains(c.Id)), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(views.OrderBy(v => ids.IndexOf(v.Id)).ToList(), ct);
    }
}

/// <summary>GET /v1/platform/companies/{id}: with its members, its count of stores, its subscription and invoices</summary>
public sealed class GetCompany(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<PlatformCompanyDetail>
{
    public override void Configure()
    {
        Get("/v1/platform/companies/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(await PlatformCompanies.Detail(db, Route<string>("id", isRequired: false) ?? "", ct), ct);
    }
}

/// <summary>The body of a block: why, kept and shown</summary>
[OptionalBody]
public sealed class ReasonRequest
{
    public string? Reason { get; set; }
}

public sealed class ReasonValidator : Validator<ReasonRequest>
{
    public ReasonValidator() => RuleFor(r => r.Reason).NotBlank().MaxLength(500);
}

public static class CompanyBlocks
{
    public static async Task<PlatformCompanyDetail> Set(AppDbContext db, Writes writes, AccessCache accesses, PlatformCaller caller,
        string id, string? reason, CancellationToken ct)
    {
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var now = Clock.Now();
            var company = await db.Companies.FromSql($"select * from company where id = {id} for update").FirstOrDefaultAsync(ct)
                ?? throw Problem.NotFound().ToException();
            if (company.Status == "cancelled")
            {
                throw Problem.Conflict("company_cancelled", "A empresa foi cancelada.").ToException();
            }
            var data = new Dictionary<string, object?>();
            if (reason is not null)
            {
                company.Status = "suspended";
                company.BlockedAt = now;
                company.BlockedReason = reason;
                await db.RefreshTokens.Where(t => t.CompanyId == id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAt, now), ct);
                data["reason"] = reason;
            }
            else
            {
                company.Status = "active";
                company.BlockedAt = null;
                company.BlockedReason = null;
            }
            await PlatformAuditLog.Add(db, caller, reason is null ? "company.unblocked" : "company.blocked", "company", id, data);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        return await PlatformCompanies.Detail(db, id, ct);
    }
}

/// <summary>POST /v1/platform/companies/{id}/block with the reason</summary>
public sealed class BlockCompany(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator)
    : Endpoint<ReasonRequest, PlatformCompanyDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/companies/{id}/block");
    }

    public override async Task HandleAsync(ReasonRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await CompanyBlocks.Set(db, writes, accesses, caller, Route<string>("id", isRequired: false) ?? "",
            r.Reason!.Trim(), ct), ct);
    }
}

/// <summary>POST /v1/platform/companies/{id}/unblock</summary>
public sealed class UnblockCompany(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator)
    : EndpointWithoutRequest<PlatformCompanyDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/companies/{id}/unblock");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await CompanyBlocks.Set(db, writes, accesses, caller, Route<string>("id", isRequired: false) ?? "", null, ct), ct);
    }
}
