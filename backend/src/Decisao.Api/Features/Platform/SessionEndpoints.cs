using System.Text.Json.Serialization;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Platform;

// Sign in of a platform account (docs/10 §3.1), in two steps:
//
//  1. POST /auth/signin with e-mail and password answers a challenge (a token of 5 minutes)
//     and the step left: "totp" (the code of the app) or, while the account has no second
//     factor yet, "setup", with a new secret and its otpauth:// URL for the QR code.
//  2. POST /auth/verify with the challenge and the code answers the tokens of the session; on
//     "setup" the code proves the app holds the secret, which is then turned on.
//
// MaxFailed wrong passwords or codes in a row lock the account for 15 minutes. The refresh
// tokens rotate as those of the companies: each is used once, and one used again revokes its
// whole session. Sessions last RefreshTtl at most: an operator signs in again every day.

public sealed record AccountView(Guid Id, string Email, string Name, string Role, string Status, Guid? PartnerId, bool MfaEnabled,
    DateTime? LastLoginAt, DateTime CreatedAt)
{
    public static AccountView Of(PlatformAccount a) =>
        new(a.Id, a.Email, a.Name, a.Role, a.Status, a.PartnerId, a.TotpEnabledAt is not null, a.LastLoginAt, a.CreatedAt);
}

public sealed record ChallengeView(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Secret,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OtpauthUrl,
    string Step, string Challenge, DateTime ChallengeExpiresAt);

public sealed record PlatformTokens(string AccessToken, DateTime AccessTokenExpiresAt, string RefreshToken, DateTime RefreshTokenExpiresAt,
    AccountView Account);

public static class PlatformSessions
{
    public const int MaxFailed = 5;
    public static readonly TimeSpan ChallengeTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan RefreshTtl = TimeSpan.FromHours(12);
    public const string TotpIssuer = "Decisão";

    public static ProblemException Locked() => Problem.Unauthorized("account_locked",
        "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.").ToException();

    public static ProblemException Blocked() => Problem.Forbidden("account_blocked", "Esta conta está bloqueada.").ToException();

    public static ProblemException InvalidRefresh() => Problem.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.").ToException();

    /// <summary>Counts a wrong password or code, locking the account at MaxFailed, and commits it before the error</summary>
    public static async Task<ProblemException> Fail(Write write, PlatformAccount a, ProblemException error, CancellationToken ct)
    {
        a.FailedLoginCount++;
        if (a.FailedLoginCount >= MaxFailed)
        {
            a.FailedLoginCount = 0;
            a.LockedUntil = Clock.Now().AddMinutes(15);
            SecurityLog.Event("platform_account_locked", "accountId", a.Id);
        }
        await write.Db.Sql.Update(a, ct);
        await write.Commit(ct);
        return error;
    }

    public static (string? Ip, string? UserAgent) Client(HttpContext context)
    {
        var agent = context.Request.Headers.UserAgent.ToString();
        if (agent.Length > 500)
        {
            agent = agent[..500];
        }
        return (ClientIp.Of(context), agent.Length == 0 ? null : agent);
    }

    /// <summary>Starts (or continues, family) a session of the account: its refresh token row and the tokens</summary>
    public static async Task<PlatformTokens> Issue(AppDbContext db, JwtTokens jwt, AppSettings settings, HttpContext context, PlatformAccount a,
        Guid family, DateTime now)
    {
        var refresh = OpaqueTokens.New();
        var refreshExpires = now + RefreshTtl;
        var (ip, agent) = Client(context);
        await db.Sql.Insert(new PlatformSession
        {
            Id = Ids.New(), AccountId = a.Id, FamilyId = family, TokenHash = OpaqueTokens.Hash(refresh), ExpiresAt = refreshExpires,
            UserAgent = agent, Ip = ip, CreatedAt = now,
        });
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);
        var token = jwt.IssuePlatform(a.Id, a.Email, a.Role, family, false, now, accessExpires);
        return new PlatformTokens(token, accessExpires, refresh, refreshExpires, AccountView.Of(a));
    }

    public static async Task<PlatformAccount?> Locked(AppDbContext db, Guid id, CancellationToken ct)
    {
        await db.Sql.Execute($"select 1 from platform_account where id = {id} for update", ct);
        return await db.Sql.Find<PlatformAccount>(id, ct);
    }
}

public sealed class PlatformSignInRequest
{
    public string? Email { get; set; }
    public string? Password { get; set; }
}

public sealed class PlatformSignInValidator : Validator<PlatformSignInRequest>
{
    public PlatformSignInValidator()
    {
        RuleFor(r => r.Email).NotBlank();
        RuleFor(r => r.Password).NotBlank();
    }
}

/// <summary>POST /v1/platform/auth/signin</summary>
public sealed class PlatformSignIn(AppDbContext db, Writes writes, Passwords passwords, Sealer sealer, JwtTokens jwt)
    : Endpoint<PlatformSignInRequest, ChallengeView>
{
    public override void Configure()
    {
        Post("/v1/platform/auth/signin");
    }

    public override async Task HandleAsync(PlatformSignInRequest request, CancellationToken ct)
    {
        var email = RuleExtensions.NormalizeEmail(request.Email!);
        ChallengeView view;
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var now = Clock.Now();
            await db.Sql.Execute($"select 1 from platform_account where email = {email} for update", ct);
            var a = await db.Sql.First<PlatformAccount>($"t.email = {email}", ct: ct);
            if (a is null)
            {
                await passwords.MatchDummy(request.Password!);
                throw Problem.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.").ToException();
            }
            if (a.LockedUntil > now)
            {
                throw PlatformSessions.Locked();
            }
            if (!await passwords.Matches(request.Password!, a.PasswordHash))
            {
                throw await PlatformSessions.Fail(write, a,
                    Problem.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.").ToException(), ct);
            }
            if (a.Status != "active")
            {
                throw PlatformSessions.Blocked();
            }
            string? secret = null, url = null;
            var step = "totp";
            if (a.TotpEnabledAt is null)
            {
                // A new secret at each try of the setup: the one of the challenge is the one confirmed
                step = "setup";
                secret = Totp.NewSecret();
                a.TotpSecret = sealer.Seal(secret);
                url = Totp.Url(PlatformSessions.TotpIssuer, a.Email, secret);
                await db.Sql.Update(a, ct);
            }
            var expires = now + PlatformSessions.ChallengeTtl;
            var challenge = jwt.IssuePlatform(a.Id, a.Email, a.Role, Ids.New(), true, now, expires);
            await write.Commit(ct);
            view = new ChallengeView(secret, url, step, challenge, expires);
        }
        await Send.OkAsync(view, ct);
    }
}

public sealed class PlatformVerifyRequest
{
    public string? Challenge { get; set; }
    public string? Code { get; set; }
}

public sealed class PlatformVerifyValidator : Validator<PlatformVerifyRequest>
{
    public PlatformVerifyValidator()
    {
        RuleFor(r => r.Challenge).NotBlank();
        RuleFor(r => r.Code).NotBlank();
    }
}

/// <summary>POST /v1/platform/auth/verify</summary>
public sealed class PlatformVerify(AppDbContext db, Writes writes, Sealer sealer, JwtTokens jwt, AppSettings settings)
    : Endpoint<PlatformVerifyRequest, PlatformTokens>
{
    public override void Configure()
    {
        Post("/v1/platform/auth/verify");
    }

    public override async Task HandleAsync(PlatformVerifyRequest request, CancellationToken ct)
    {
        var (claims, code) = await jwt.ValidatePlatform(request.Challenge!, true);
        if (claims is null)
        {
            throw Problem.Unauthorized(code, "O tempo para o código acabou. Entre de novo.").ToException();
        }
        PlatformTokens response;
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var now = Clock.Now();
            var a = await PlatformSessions.Locked(db, claims.AccountId, ct);
            if (a?.TotpSecret is null)
            {
                throw Problem.Unauthorized("token_invalid", "Entre de novo.").ToException();
            }
            if (a.LockedUntil > now)
            {
                throw PlatformSessions.Locked();
            }
            if (a.Status != "active")
            {
                throw PlatformSessions.Blocked();
            }
            var step = Totp.Check(sealer.Open(a.TotpSecret), request.Code!.Replace(" ", ""), now, a.TotpLastStep);
            if (step is null)
            {
                throw await PlatformSessions.Fail(write, a, Problem.Unauthorized("invalid_code",
                    "Código inválido. Confira o horário do celular e tente o próximo.").ToException(), ct);
            }
            var setup = a.TotpEnabledAt is null;
            a.TotpLastStep = step.Value;
            a.TotpEnabledAt ??= now;
            a.FailedLoginCount = 0;
            a.LockedUntil = null;
            a.LastLoginAt = now;
            await db.Sql.Update(a, ct);
            var caller = new PlatformCaller(a.Id, a.Email, a.Role, a.PartnerId, Guid.Empty, PlatformSessions.Client(HttpContext).Ip);
            if (setup)
            {
                await PlatformAuditLog.Add(db, caller, "mfa.enabled", "account", a.Id.ToString());
            }
            await PlatformAuditLog.Add(db, caller, "signin", "account", a.Id.ToString());
            response = await PlatformSessions.Issue(db, jwt, settings, HttpContext, a, Ids.New(), now);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}

public sealed class PlatformRefreshRequest
{
    public string? RefreshToken { get; set; }
}

public sealed class PlatformRefreshValidator : Validator<PlatformRefreshRequest>
{
    public PlatformRefreshValidator() => RuleFor(r => r.RefreshToken).NotBlank();
}

/// <summary>POST /v1/platform/auth/refresh</summary>
public sealed class PlatformRefresh(AppDbContext db, Writes writes, JwtTokens jwt, AppSettings settings)
    : Endpoint<PlatformRefreshRequest, PlatformTokens>
{
    public override void Configure()
    {
        Post("/v1/platform/auth/refresh");
    }

    public override async Task HandleAsync(PlatformRefreshRequest request, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(request.RefreshToken!);
        PlatformTokens response;
        await using (var write = await writes.BeginGlobal(null, ct))
        {
            var now = Clock.Now();
            await db.Sql.Execute($"select 1 from platform_session where token_hash = {hash} for update", ct);
            var session = await db.Sql.First<PlatformSession>($"t.token_hash = {hash}", ct: ct) ?? throw PlatformSessions.InvalidRefresh();
            if (session.RevokedAt is not null)
            {
                // Used again: someone else holds this session too; it ends for both
                SecurityLog.Event(HttpContext, "platform_refresh_token_reuse", "accountId", session.AccountId);
                await db.Sql.Execute($"update platform_session set revoked_at = {now} where family_id = {session.FamilyId} and revoked_at is null", ct);
                await write.Commit(ct);
                throw PlatformSessions.InvalidRefresh();
            }
            if (session.ExpiresAt <= now)
            {
                throw PlatformSessions.InvalidRefresh();
            }
            var a = await db.Sql.Find<PlatformAccount>(session.AccountId, ct);
            if (a is null || a.Status != "active")
            {
                throw PlatformSessions.InvalidRefresh();
            }
            session.RevokedAt = now;
            await db.Sql.Update(session, ct);
            response = await PlatformSessions.Issue(db, jwt, settings, HttpContext, a, session.FamilyId, now);
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}

/// <summary>POST /v1/platform/auth/signout: the session of the refresh token ends</summary>
public sealed class PlatformSignOut(AppDbContext db) : Endpoint<PlatformRefreshRequest>
{
    public override void Configure()
    {
        Post("/v1/platform/auth/signout");
    }

    public override async Task HandleAsync(PlatformRefreshRequest request, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(request.RefreshToken!);
        var now = Clock.Now();
        await db.Sql.Execute($"""
            update platform_session set revoked_at = {now}
            where revoked_at is null and family_id in (select family_id from platform_session where token_hash = {hash})
            """, ct);
        await Send.NoContentAsync(ct);
    }
}

/// <summary>GET /v1/platform/auth/me</summary>
public sealed class PlatformMe(AppDbContext db, PlatformAuthenticator authenticator) : EndpointWithoutRequest<AccountView>
{
    public override void Configure()
    {
        Get("/v1/platform/auth/me");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var a = await db.Sql.Find<PlatformAccount>(caller.AccountId, ct)
            ?? throw Problem.Unauthorized("token_invalid", "Entre de novo.").ToException();
        await Send.OkAsync(AccountView.Of(a), ct);
    }
}

public sealed class PlatformPasswordRequest
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
}

public sealed class PlatformPasswordValidator : Validator<PlatformPasswordRequest>
{
    public PlatformPasswordValidator()
    {
        RuleFor(r => r.CurrentPassword).NotBlank();
        RuleFor(r => r.NewPassword).Required();
    }
}

/// <summary>PUT /v1/platform/auth/password: the other sessions of the account end</summary>
public sealed class PlatformChangePassword(AppDbContext db, Writes writes, Passwords passwords, PlatformAuthenticator authenticator)
    : Endpoint<PlatformPasswordRequest>
{
    public override void Configure()
    {
        Put("/v1/platform/auth/password");
    }

    public override async Task HandleAsync(PlatformPasswordRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var errors = new FieldErrors();
        foreach (var message in Passwords.PolicyErrors(request.NewPassword, caller.Email))
        {
            errors.Add("newPassword", message);
        }
        errors.ThrowIfAny();
        await using (var write = await writes.BeginGlobal(caller.AccountId, ct))
        {
            var now = Clock.Now();
            var a = await PlatformSessions.Locked(db, caller.AccountId, ct);
            if (a is null || !await passwords.Matches(request.CurrentPassword!, a.PasswordHash))
            {
                throw Problem.Invalid("currentPassword", "Senha atual incorreta.").ToException();
            }
            a.PasswordHash = await passwords.Hash(request.NewPassword!);
            a.UpdatedAt = now;
            await db.Sql.Update(a, ct);
            await db.Sql.Execute(
                $"update platform_session set revoked_at = {now} where account_id = {a.Id} and family_id <> {caller.SessionId} and revoked_at is null", ct);
            await PlatformAuditLog.Add(db, caller, "password.changed", "account", a.Id.ToString());
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
