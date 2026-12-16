using System.Text.Json.Serialization;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Platform;

// The user accounts of every company (custom_user), for the operators (docs/10 §3.2): a blocked
// account enters no company (its access is inactive, signin answers account_blocked) and its
// sessions end; signing it out ends them without blocking it.

public class PlatformUserView
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Email { get; init; } = "";
    public DateTime? CreatedAt { get; init; }
    public DateTime? LastLoginAt { get; init; }
    public DateTime? BlockedAt { get; init; }
    public string? BlockedReason { get; init; }
    public long Companies { get; init; }
    public bool MfaEnabled { get; init; }
    public bool SocialLoginEnabled { get; init; }
    public DateTime? SocialLoginDisabledAt { get; init; }
    public string? SocialLoginDisabledBy { get; init; }
    public IReadOnlyList<string> SocialProviders { get; set; } = [];
}

public sealed record UserMembershipView(string CompanyId, string TradeName, string CompanyStatus, string Status, IReadOnlyList<string> Roles);

public sealed class PlatformUserDetail : PlatformUserView
{
    [JsonPropertyOrder(1)] public long Sessions { get; set; }
    [JsonPropertyOrder(2)] public IReadOnlyList<UserMembershipView> Memberships { get; set; } = [];
}

public static class PlatformUsers
{
    public static IQueryable<T> Views<T>(AppDbContext db, IQueryable<Domain.Entities.CustomUser> query) where T : PlatformUserView, new() =>
        query.AsNoTracking().Select(u => new T
        {
            Id = u.Id, Name = u.Name, Email = u.Email, CreatedAt = u.CreatedAt, LastLoginAt = u.LastLoginAt, BlockedAt = u.BlockedAt,
            BlockedReason = u.BlockedReason, Companies = db.UserCompanies.LongCount(uc => uc.UserId == u.Id),
            MfaEnabled = u.TotpEnabledAt != null, SocialLoginEnabled = u.SocialLoginDisabledAt == null,
            SocialLoginDisabledAt = u.SocialLoginDisabledAt, SocialLoginDisabledBy = u.SocialLoginDisabledBy,
        });

    /// <summary>The accounts of Google and Apple linked to each user of the list</summary>
    public static async Task WithProviders<T>(AppDbContext db, IReadOnlyList<T> list, CancellationToken ct) where T : PlatformUserView
    {
        var ids = list.Select(u => u.Id).ToList();
        var providers = (await db.UserIdentities.AsNoTracking().Where(i => ids.Contains(i.UserId))
                .Select(i => new { i.UserId, i.Provider }).ToListAsync(ct))
            .ToLookup(i => i.UserId, i => i.Provider);
        foreach (var user in list)
        {
            user.SocialProviders = Common.Security.SocialVerifier.Providers.Where(providers[user.Id].Contains).ToList();
        }
    }

    /// <summary>One user with its open sessions and its companies; 404 when it does not exist</summary>
    public static async Task<PlatformUserDetail> Detail(AppDbContext db, Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var view = await Views<PlatformUserDetail>(db, db.CustomUsers.Where(u => u.Id == id)).FirstOrDefaultAsync(ct)
            ?? throw Problem.NotFound().ToException();
        await WithProviders(db, [view], ct);
        var now = Clock.Now();
        view.Sessions = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null && t.ExpiresAt > now)
            .Select(t => t.FamilyId).Distinct().LongCountAsync(ct);
        var memberships = await (
            from uc in db.UserCompanies
            join c in db.Companies on uc.CompanyId equals c.Id
            where uc.UserId == id
            orderby c.TradeName
            select new { c.Id, c.TradeName, CompanyStatus = c.Status, uc.Status, uc.Roles }).AsNoTracking().ToListAsync(ct);
        view.Memberships = memberships.Select(m => new UserMembershipView(m.Id, m.TradeName, m.CompanyStatus, m.Status, m.Roles ?? []))
            .ToList();
        return view;
    }

    /// <summary>Blocks (with the reason), unblocks or signs out the user of the path, audited</summary>
    public static async Task<PlatformUserDetail> Set(AppDbContext db, Writes writes, AccessCache accesses, PlatformCaller caller,
        string? path, string action, string? reason, CancellationToken ct)
    {
        var id = Ids.FromPath(path);
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var now = Clock.Now();
            var user = await db.CustomUsers.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw Problem.NotFound().ToException();
            var data = new Dictionary<string, object?>();
            switch (action)
            {
                case "user.blocked":
                    data["reason"] = reason;
                    user.BlockedAt = now;
                    user.BlockedReason = reason;
                    break;
                case "user.unblocked":
                    user.BlockedAt = null;
                    user.BlockedReason = null;
                    break;
            }
            if (action != "user.unblocked")
            {
                await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAt == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(t => t.RevokedAt, now), ct);
            }
            await PlatformAuditLog.Add(db, caller, action, "user", id.ToString(), data);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        return await Detail(db, id, ct);
    }
}

/// <summary>GET /v1/platform/users?q=&amp;blocked=true</summary>
public sealed class ListPlatformUsers(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<List<PlatformUserView>>
{
    public override void Configure()
    {
        Get("/v1/platform/users");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var q = parameters.Get("q") ?? "";
        var pattern = PlatformCompanies.Like(q);
        var blocked = parameters.Flag("blocked");
        var query = db.CustomUsers.Where(u => (q == "" || EF.Functions.ILike(u.Name, pattern) || EF.Functions.ILike(u.Email, pattern))
            && (!blocked || u.BlockedAt != null));
        var total = await query.LongCountAsync(ct);
        var list = await PlatformUsers.Views<PlatformUserView>(db,
                query.OrderBy(u => u.CreatedAt == null).ThenByDescending(u => u.CreatedAt).ThenBy(u => u.Id).Skip(page * size).Take(size))
            .ToListAsync(ct);
        await PlatformUsers.WithProviders(db, list, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list, ct);
    }
}

/// <summary>GET /v1/platform/users/{id}: with its companies and its open sessions</summary>
public sealed class GetPlatformUser(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<PlatformUserDetail>
{
    public override void Configure()
    {
        Get("/v1/platform/users/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Operator();
        await Send.OkAsync(await PlatformUsers.Detail(db, Ids.FromPath(Route<string>("id", isRequired: false)), ct), ct);
    }
}

/// <summary>POST /v1/platform/users/{id}/block with the reason</summary>
public sealed class BlockPlatformUser(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator)
    : Endpoint<ReasonRequest, PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/block");
    }

    public override async Task HandleAsync(ReasonRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformUsers.Set(db, writes, accesses, caller, Route<string>("id", isRequired: false), "user.blocked",
            r.Reason!.Trim(), ct), ct);
    }
}

/// <summary>
/// POST /v1/platform/users/{id}/reset-mfa with the reason: the support turns off the second
/// factor of a user who lost the phone and the recovery codes (02 §5.6), after checking who asks.
/// The sessions end and the user hears of it by e-mail; 409 mfa_disabled when it is not on.
/// </summary>
public sealed class ResetPlatformUserMfa(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator,
    Common.Settings.AppSettings settings) : Endpoint<ReasonRequest, PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/reset-mfa");
    }

    public override async Task HandleAsync(ReasonRequest r, CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var user = await Features.Auth.Mfa.SecondFactor.Reset(db, id, ct);
            await Common.Mail.MailOutbox.Enqueue(db, null, user.Email, "mfa_disabled", new Dictionary<string, string>
            {
                ["name"] = user.Name, ["by"] = "o suporte da plataforma", ["link"] = settings.WebUrl + "/account/security",
            });
            await PlatformAuditLog.Add(db, caller, "user.mfa_reset", "user", id.ToString(),
                new Dictionary<string, object?> { ["reason"] = r.Reason!.Trim() });
            await write.Commit(ct);
        }
        accesses.Invalidate();
        await Send.OkAsync(await PlatformUsers.Detail(db, id, ct), ct);
    }
}

/// <summary>POST /v1/platform/users/{id}/unblock</summary>
public sealed class UnblockPlatformUser(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator)
    : EndpointWithoutRequest<PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/unblock");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformUsers.Set(db, writes, accesses, caller, Route<string>("id", isRequired: false), "user.unblocked",
            null, ct), ct);
    }
}

/// <summary>POST /v1/platform/users/{id}/signout: every session of the user ends</summary>
public sealed class SignOutPlatformUser(AppDbContext db, Writes writes, AccessCache accesses, PlatformAuthenticator authenticator)
    : EndpointWithoutRequest<PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/signout");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Operator();
        await Send.OkAsync(await PlatformUsers.Set(db, writes, accesses, caller, Route<string>("id", isRequired: false), "user.signed_out",
            null, ct), ct);
    }
}

/// <summary>
/// POST /v1/platform/users/{id}/disable-social-login with the reason: the support turns off the
/// sign in with Google and Apple of a user who asked for it (02 §5.7), after checking who asks. The
/// accounts linked are unlinked, the sessions end, the user hears of it by e-mail and only the
/// support turns it on again; 409 social_login_disabled when it is off.
/// </summary>
public sealed class DisablePlatformUserSocialLogin(AppDbContext db, Writes writes, AccessCache accesses,
    PlatformAuthenticator authenticator, Common.Settings.AppSettings settings) : Endpoint<ReasonRequest, PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/disable-social-login");
    }

    public override async Task HandleAsync(ReasonRequest r, CancellationToken ct) =>
        await Send.OkAsync(await PlatformUserSocialLogin.Set(db, writes, accesses, await authenticator.Operator(), settings,
            Route<string>("id", isRequired: false), false, r.Reason!.Trim(), ct), ct);
}

/// <summary>POST /v1/platform/users/{id}/enable-social-login with the reason; 409 social_login_enabled when it is on</summary>
public sealed class EnablePlatformUserSocialLogin(AppDbContext db, Writes writes, AccessCache accesses,
    PlatformAuthenticator authenticator, Common.Settings.AppSettings settings) : Endpoint<ReasonRequest, PlatformUserDetail>
{
    public override void Configure()
    {
        Post("/v1/platform/users/{id}/enable-social-login");
    }

    public override async Task HandleAsync(ReasonRequest r, CancellationToken ct) =>
        await Send.OkAsync(await PlatformUserSocialLogin.Set(db, writes, accesses, await authenticator.Operator(), settings,
            Route<string>("id", isRequired: false), true, r.Reason!.Trim(), ct), ct);
}

public static class PlatformUserSocialLogin
{
    public static async Task<PlatformUserDetail> Set(AppDbContext db, Writes writes, AccessCache accesses, PlatformCaller caller,
        Common.Settings.AppSettings settings, string? path, bool enable, string reason, CancellationToken ct)
    {
        var id = Ids.FromPath(path);
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var user = enable
                ? await Features.Auth.Social.SocialLogin.Enable(db, id, true, ct)
                : await Features.Auth.Social.SocialLogin.Disable(db, id, "platform", null, ct);
            await Common.Mail.MailOutbox.Enqueue(db, null, user.Email, enable ? "social_login_enabled" : "social_login_disabled",
                new Dictionary<string, string>
                {
                    ["name"] = user.Name, ["by"] = "o suporte da plataforma", ["link"] = settings.WebUrl + "/account/security",
                });
            await PlatformAuditLog.Add(db, caller, enable ? "user.social_login_enabled" : "user.social_login_disabled", "user", id.ToString(),
                new Dictionary<string, object?> { ["reason"] = reason });
            await write.Commit(ct);
        }
        accesses.Invalidate();
        return await PlatformUsers.Detail(db, id, ct);
    }
}
