using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Mfa;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Social;

// The sign in with Google and with Apple (02 §5.7), optional: the e-mail and password always
// work. The client signs the person in at the provider and sends its ID token (SocialVerifier
// checks it). The account of the provider is linked to a user of ours (user_identity) the first
// time, by the e-mail the provider checked, or by the user signed in (Minha conta, needed for the
// e-mails hidden by Apple); a person without an account creates it with the e-mail and the
// password. The second factor is still asked.
//
// An owner of a company of the user, or the support at the user's request, turns it off for the
// user (social_login_disabled_at): the accounts linked are unlinked, the sessions end and only the
// password signs in, until an owner or the support turns it on again (an owner cannot turn on what
// the support turned off).

public sealed record SocialIdentityView(string Provider, string? Email, DateTime CreatedAt, DateTime? LastUsedAt);

public sealed record SocialStatus(bool Enabled, DateTime? DisabledAt, string? DisabledBy, IReadOnlyList<string> Providers,
    IReadOnlyList<SocialIdentityView> Identities);

[BodyName("request")]
public sealed class SocialRequest
{
    public string? Provider { get; init; }
    public string? IdToken { get; init; }
    public string? Nonce { get; init; }
    public string? TenantId { get; init; }
}

public sealed class SocialRequestValidator : Validator<SocialRequest>
{
    public SocialRequestValidator()
    {
        RuleFor(r => r.Provider).NotBlank();
        RuleFor(r => r.IdToken).NotBlank().MaxLength(8192);
        RuleFor(r => r.Nonce).MaxLength(255);
    }
}

public static class SocialLogin
{
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["google"] = "Google", ["apple"] = "Apple",
    };

    public static ProblemException Disabled() => Problem.Forbidden("social_login_disabled",
        "O login com Google e Apple está desativado nesta conta. Entre com o e-mail e a senha.").ToException();

    /// <summary>
    /// Checks the provider and the ID token of the request: 422 for an unknown provider, 503
    /// social_login_unavailable for one not configured, 401 invalid_social_token for a token that
    /// does not check
    /// </summary>
    public static async Task<SocialIdentity> Identity(SocialVerifier verifier, HttpContext context, SocialRequest request,
        CancellationToken ct)
    {
        var provider = request.Provider!;
        if (!SocialVerifier.Providers.Contains(provider))
        {
            throw Problem.Invalid("provider", "Use google ou apple.").ToException();
        }
        if (!verifier.Configured(provider))
        {
            throw new Problem(503, "social_login_unavailable", "Indisponível",
                $"O login com {Names[provider]} não está disponível.").ToException();
        }
        var id = await verifier.Verify(provider, request.IdToken!, request.Nonce, ct);
        if (id is null)
        {
            SecurityLog.Event(context, "social_token_invalid", "provider", provider);
            throw Problem.Unauthorized("invalid_social_token",
                $"Não foi possível confirmar a sua conta {Names[provider]}. Tente de novo.").ToException();
        }
        return id;
    }

    /// <summary>Links the account of the provider to the user and tells them by e-mail</summary>
    public static void Link(AppDbContext db, AppSettings settings, string? company, CustomUser user, SocialIdentity id, DateTime now)
    {
        db.UserIdentities.Add(new UserIdentity
        {
            Id = Ids.New(), UserId = user.Id, Provider = id.Provider, Subject = id.Subject,
            Email = id.Email.Length > 0 ? id.Email : null, CreatedAt = now, LastUsedAt = now,
        });
        SecondFactor.Notify(db, settings, company, user, "social_login_linked", ("provider", Names[id.Provider]));
    }

    /// <summary>The sign in with the providers of the user: on or off, the providers configured and the accounts linked</summary>
    public static async Task<SocialStatus> Status(AppDbContext db, SocialVerifier verifier, Guid userId, CancellationToken ct)
    {
        var user = await db.CustomUsers.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.SocialLoginDisabledAt, u.SocialLoginDisabledBy }).FirstOrDefaultAsync(ct)
            ?? throw Problem.NotFound().ToException();
        var identities = (await db.UserIdentities.AsNoTracking().Where(i => i.UserId == userId).ToListAsync(ct))
            .OrderBy(i => SocialVerifier.Providers.ToList().IndexOf(i.Provider))
            .Select(i => new SocialIdentityView(i.Provider, i.Email, i.CreatedAt, i.LastUsedAt)).ToList();
        return new SocialStatus(user.SocialLoginDisabledAt is null, user.SocialLoginDisabledAt, user.SocialLoginDisabledBy,
            verifier.Enabled(), identities);
    }

    /// <summary>
    /// Turns the sign in with the providers off for the user, by an owner of a company of the user
    /// ("owner") or the support ("platform"): the accounts linked are unlinked and the sessions
    /// end, but the one kept. 409 social_login_disabled when it was off already. In the write of
    /// the caller.
    /// </summary>
    public static async Task<CustomUser> Disable(AppDbContext db, Guid userId, string by, Guid? kept, CancellationToken ct)
    {
        var user = await db.CustomUsers.FromSql($"select * from custom_user where id = {userId} for update").FirstOrDefaultAsync(ct)
            ?? throw Problem.NotFound().ToException();
        if (user.SocialLoginDisabledAt is not null)
        {
            throw Problem.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.").ToException();
        }
        var now = Clock.Now();
        user.SocialLoginDisabledAt = now;
        user.SocialLoginDisabledBy = by;
        user.UpdatedAt = now;
        await db.UserIdentities.Where(i => i.UserId == userId).ExecuteDeleteAsync(ct);
        await RefreshTokens.RevokeUser(db, userId, kept, ct);
        return user;
    }

    /// <summary>
    /// Turns it on again: 409 social_login_enabled when it is on; an owner (byPlatform false)
    /// cannot turn on what the support turned off (403 social_login_disabled_by_platform)
    /// </summary>
    public static async Task<CustomUser> Enable(AppDbContext db, Guid userId, bool byPlatform, CancellationToken ct)
    {
        var user = await db.CustomUsers.FromSql($"select * from custom_user where id = {userId} for update").FirstOrDefaultAsync(ct)
            ?? throw Problem.NotFound().ToException();
        if (user.SocialLoginDisabledAt is null)
        {
            throw Problem.Conflict("social_login_enabled", "O login com Google e Apple já está ativo para este usuário.").ToException();
        }
        if (!byPlatform && user.SocialLoginDisabledBy == "platform")
        {
            throw Problem.Forbidden("social_login_disabled_by_platform",
                "O login com Google e Apple deste usuário foi desativado pelo suporte; só o suporte pode reativá-lo.").ToException();
        }
        user.SocialLoginDisabledAt = null;
        user.SocialLoginDisabledBy = null;
        user.UpdatedAt = Clock.Now();
        return user;
    }
}

/// <summary>
/// POST /v1/auth/social: the ID token of Google or Apple gives the tokens of a new session (or the
/// challenge of the second factor), as the password does in signin. The account of the provider
/// already linked names the user; else the e-mail the provider checked, which links it. 401
/// social_account_not_found when neither finds a user.
/// </summary>
public sealed class SocialSignInEndpoint(AppDbContext db, Writes writes, TokenIssuer issuer, JwtTokens jwt, SocialVerifier verifier,
    AppSettings settings) : Endpoint<SocialRequest, AuthResponse>
{
    public override void Configure()
    {
        Post("/v1/auth/social");
    }

    public override async Task HandleAsync(SocialRequest request, CancellationToken ct)
    {
        var id = await SocialLogin.Identity(verifier, HttpContext, request, ct);
        var name = SocialLogin.Names[id.Provider];
        Guid? userId = await db.UserIdentities.AsNoTracking().Where(i => i.Provider == id.Provider && i.Subject == id.Subject)
            .Select(i => (Guid?)i.UserId).FirstOrDefaultAsync(ct);
        var linked = userId is not null;
        if (!linked && id.Email.Length > 0 && id.EmailVerified)
        {
            userId = await db.CustomUsers.AsNoTracking().Where(u => u.Email == id.Email).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        }
        if (userId is not { } found)
        {
            throw Problem.Unauthorized("social_account_not_found",
                $"Não há conta com este e-mail {name}. Entre com o e-mail e a senha, ou crie a sua conta.").ToException();
        }
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(found, ct))
        {
            var now = Clock.Now();
            var user = await RefreshTokens.LockUser(db, found, ct);
            if (user.LockedUntil > now)
            {
                throw SecondFactor.Locked();
            }
            if (user.SocialLoginDisabledAt is not null)
            {
                throw SocialLogin.Disabled();
            }
            if (user.BlockedAt is not null)
            {
                throw AuthProblems.AccountBlocked();
            }
            if (linked)
            {
                await db.UserIdentities.Where(i => i.Provider == id.Provider && i.Subject == id.Subject)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.LastUsedAt, now), ct);
            }
            else
            {
                if (await db.UserIdentities.AnyAsync(i => i.UserId == user.Id && i.Provider == id.Provider, ct))
                {
                    // Another account of the provider is linked to the user: this one is not taken over
                    throw Problem.Unauthorized("social_account_not_found",
                        $"Esta conta {name} não está conectada à sua conta. Entre com o e-mail e a senha, ou com a conta {name} conectada.")
                        .ToException();
                }
                string? company = null;
                try
                {
                    company = await SignIn.SignInEndpoint.ChooseCompany(db, user, null, ct);
                }
                catch (ProblemException)
                {
                    // No company: the e-mail goes without one
                }
                SocialLogin.Link(db, settings, company, user, id, now);
                SecurityLog.Event(HttpContext, "social_linked", "userId", user.Id);
            }
            // With the second factor, the provider gives a challenge, as the password does
            if (user.TotpEnabledAt is not null)
            {
                await write.Commit(ct);
                await Send.ResultAsync(TypedResults.Json(SecondFactor.Challenge(jwt, user.Id, request.TenantId),
                    Common.Json.JsonConventions.Options));
                return;
            }
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.LastLoginAt = now;
            var chosen = await SignIn.SignInEndpoint.ChooseCompany(db, user, request.TenantId, ct);
            (response, _) = await issuer.Issue(db, user, chosen, null, ClientInfo.Of(HttpContext), ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}

/// <summary>GET /v1/auth/social: the sign in with Google and Apple of the user signed in</summary>
public sealed class SocialStatusEndpoint(AppDbContext db, Authenticator authenticator, SocialVerifier verifier)
    : EndpointWithoutRequest<SocialStatus>
{
    public override void Configure()
    {
        Get("/v1/auth/social");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        await Send.OkAsync(await SocialLogin.Status(db, verifier, caller.UserId, ct), ct);
    }
}

/// <summary>
/// POST /v1/auth/social/link: the user signed in links an account of the provider. 409
/// social_identity_taken when it is linked to another user, social_identity_exists when the user
/// has another account of the provider; 403 social_login_disabled when it is off for the user.
/// </summary>
public sealed class SocialLinkEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, SocialVerifier verifier,
    AppSettings settings) : Endpoint<SocialRequest, SocialStatus>
{
    public override void Configure()
    {
        Post("/v1/auth/social/link");
    }

    public override async Task HandleAsync(SocialRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = await SocialLogin.Identity(verifier, HttpContext, request, ct);
        var name = SocialLogin.Names[id.Provider];
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var user = await RefreshTokens.LockUser(db, caller.UserId, ct);
            if (user.SocialLoginDisabledAt is not null)
            {
                throw SocialLogin.Disabled();
            }
            var owner = await db.UserIdentities.Where(i => i.Provider == id.Provider && i.Subject == id.Subject)
                .Select(i => (Guid?)i.UserId).FirstOrDefaultAsync(ct);
            if (owner is not null && owner != caller.UserId)
            {
                throw Problem.Conflict("social_identity_taken", $"Esta conta {name} já está conectada a outro usuário.").ToException();
            }
            if (owner is null)
            {
                if (await db.UserIdentities.AnyAsync(i => i.UserId == caller.UserId && i.Provider == id.Provider, ct))
                {
                    throw Problem.Conflict("social_identity_exists",
                        $"Já há uma conta {name} conectada. Desconecte-a antes de conectar outra.").ToException();
                }
                SocialLogin.Link(db, settings, caller.CompanyId, user, id, Clock.Now());
                SecurityLog.Event(HttpContext, "social_linked", "userId", user.Id);
            }
            await write.Commit(ct);
        }
        await Send.OkAsync(await SocialLogin.Status(db, verifier, caller.UserId, ct), ct);
    }
}

/// <summary>DELETE /v1/auth/social/{provider}: the user unlinks the account of the provider (404 when none is linked)</summary>
public sealed class SocialUnlinkEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, SocialVerifier verifier)
    : EndpointWithoutRequest<SocialStatus>
{
    public override void Configure()
    {
        Delete("/v1/auth/social/{provider}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var provider = Route<string>("provider", isRequired: false) ?? "";
        if (!SocialVerifier.Providers.Contains(provider))
        {
            throw Problem.NotFound().ToException();
        }
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            if (await db.UserIdentities.Where(i => i.UserId == caller.UserId && i.Provider == provider).ExecuteDeleteAsync(ct) == 0)
            {
                throw Problem.NotFound().ToException();
            }
            await write.Commit(ct);
        }
        await Send.OkAsync(await SocialLogin.Status(db, verifier, caller.UserId, ct), ct);
    }
}
