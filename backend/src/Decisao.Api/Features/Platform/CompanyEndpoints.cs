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

    /// <summary>The companies that the where (on c, the company) and the tail (order, page) pick, as the operators see them</summary>
    public static Task<List<T>> Views<T>(Sql sql, FormattableString where, FormattableString tail, CancellationToken ct)
        where T : PlatformCompanyView, new()
    {
        var map = Table<Domain.Entities.Company>.Map;
        var at = map.Width;
        return sql.Rows(new SqlText("select " + map.Select("c") + $"""
            , (select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
                (select string_agg(u.email, ', ' order by u.email) from user_company uc join custom_user u on u.id = uc.user_id
                    where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles)),
                p.name, s.status, s.trial_ends_at, pp.id, pp.name, s.partner_since
            from company c
                left join subscription s on s.company_id = c.id
                left join plan p on p.id = s.plan_id
                left join platform_partner pp on pp.id = s.partner_id
            where 
            """).Append(where).Append(tail), r =>
        {
            var c = map.Read(r, 0);
            return new T
            {
                Id = c.Id, Cnpj = c.Id, TradeName = c.TradeName, LegalName = c.LegalName, Status = c.Status, Email = c.Email,
                CreatedAt = c.CreatedAt, LastAccessAt = c.LastAccessAt, BlockedAt = c.BlockedAt, BlockedReason = c.BlockedReason,
                Members = r.GetInt64(at), Owners = r.IsDBNull(at + 1) ? null : r.GetString(at + 1),
                Plan = r.IsDBNull(at + 2) ? null : r.GetString(at + 2), SubscriptionStatus = r.IsDBNull(at + 3) ? null : r.GetString(at + 3),
                TrialEndsAt = r.IsDBNull(at + 4) ? null : r.GetDateTime(at + 4),
                Partner = r.IsDBNull(at + 5) ? null
                    : new CompanyPartner(r.GetGuid(at + 5), r.GetString(at + 6), r.IsDBNull(at + 7) ? null : r.GetDateTime(at + 7)),
            };
        }, ct);
    }

    /// <summary>One company with its stores, subscription, last invoices and members; 404 when it does not exist</summary>
    public static async Task<PlatformCompanyDetail> Detail(AppDbContext db, string id, CancellationToken ct)
    {
        var sql = db.Sql;
        var view = (await Views<PlatformCompanyDetail>(sql, $"c.id = {id}", $"", ct)).FirstOrDefault()
            ?? throw Problem.NotFound().ToException();
        view.Stores = await sql.Scalar<long>($"select count(*) from store where tenant_id = {id}", ct);
        view.Subscription = (await Subscriptions.Load(db, id, false, Clock.Now(), ct))?.View();
        var invoices = await sql.List<Domain.Entities.Invoice>(sql.From<Domain.Entities.Invoice>($"t.company_id = {id} and t.status <> 'void'")
            .Append($" order by t.period_start desc, t.number desc limit 12"), ct);
        view.Invoices = await Billing.Invoices.Views(db, invoices, ct);
        var members = await sql.Rows($"""
            select u.id, u.name, u.email, uc.status, uc.roles, u.blocked_at, u.last_login_at
            from user_company uc join custom_user u on u.id = uc.user_id where uc.company_id = {id}
            """, r => new CompanyMemberView(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? [] : r.GetFieldValue<string[]>(4), r.IsDBNull(5) ? null : r.GetDateTime(5), r.IsDBNull(6) ? null : r.GetDateTime(6)), ct);
        view.Users = members.OrderBy(m => m.Roles.Contains("owner") ? 0 : 1).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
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
        FormattableString where = $"""
            ({q} = '' or c.trade_name ilike {pattern} or c.legal_name ilike {pattern} or c.id ilike {pattern} or c.email ilike {pattern})
            and ({status} = '' or c.status = {status})
            and ({subscription} = '' or exists (select 1 from subscription x where x.company_id = c.id and x.status = {subscription}))
            and ({ofPartner} = '' or exists (select 1 from subscription x where x.company_id = c.id and x.partner_id = {partner}))
            """;
        var total = await db.Sql.Scalar<long>(new SqlText("select count(*) from company c where ").Append(where), ct);
        var views = await PlatformCompanies.Views<PlatformCompanyView>(db.Sql, where,
            $" order by c.created_at is null, c.created_at desc, c.id limit {size} offset {page * size}", ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(views, ct);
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
            await db.Sql.Execute($"select 1 from company where id = {id} for update", ct);
            var company = await db.Sql.FirstAll<Domain.Entities.Company>($"t.id = {id}", ct: ct)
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
                await db.Sql.Execute($"update refresh_token set revoked_at = {now} where company_id = {id} and revoked_at is null", ct);
                data["reason"] = reason;
            }
            else
            {
                company.Status = "active";
                company.BlockedAt = null;
                company.BlockedReason = null;
            }
            await db.Sql.Update(company, ct);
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
