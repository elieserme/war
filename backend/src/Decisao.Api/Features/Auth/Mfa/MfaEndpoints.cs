using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.Auth.Mfa;

// The second factor of a user (02 §5.6), optional: the TOTP of an authenticator app and 10
// recovery codes, each taken once. With it on, the password answers a challenge (mfaRequired)
// and POST /mfa/verify with the challenge and a code answers the tokens. The user turns it on
// (setup, then enable with a code of the app) and off (with a code); an owner of a company of
// the user, or the support, turns it off when the phone and the codes are lost.
//
// Wrong codes count as wrong passwords: MaxFailedLogins in a row lock the account for 15 minutes.

public sealed record MfaStatus(bool Enabled, DateTime? EnabledAt, int RecoveryCodesLeft);

public sealed record MfaSetup(string Secret, string OtpauthUrl);

public sealed record MfaRecoveryCodes(IReadOnlyList<string> RecoveryCodes);

[BodyName("request")]
public sealed class MfaCodeRequest
{
    public string? Code { get; init; }
}

public sealed class MfaCodeValidator : Validator<MfaCodeRequest>
{
    public MfaCodeValidator() => RuleFor(r => r.Code).NotBlank();
}

[BodyName("request")]
public sealed class MfaVerifyRequest
{
    public string? Challenge { get; init; }
    public string? Code { get; init; }
}

public sealed class MfaVerifyValidator : Validator<MfaVerifyRequest>
{
    public MfaVerifyValidator()
    {
        RuleFor(r => r.Challenge).NotBlank();
        RuleFor(r => r.Code).NotBlank();
    }
}

public static class SecondFactor
{
    public const string Issuer = "Decisão";
    public const int MaxFailedLogins = 5;

    public static ProblemException Locked() => Problem.Unauthorized("account_locked",
        "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.").ToException();

    public static ProblemException InvalidCode() => Problem.Invalid("code", "Código inválido ou já usado.").ToException();

    /// <summary>The answer of a right password for a user with the second factor</summary>
    public static MfaChallenge Challenge(JwtTokens jwt, Guid user, string? tenant)
    {
        var (token, expires) = jwt.IssueMfa(user, tenant ?? "", Clock.Now());
        return new MfaChallenge(true, token, expires);
    }

    /// <summary>
    /// Takes the code (of the app, or a recovery code) and records its use on the user (locked);
    /// whether it was right and whether it was a recovery code
    /// </summary>
    public static (bool Ok, bool Recovery) Check(Sealer sealer, CustomUser user, string code, DateTime now)
    {
        if (RecoveryCodes.Is(code))
        {
            var left = user.TotpRecoveryCodes.ToList();
            if (!RecoveryCodes.Take(left, code))
            {
                return (false, true);
            }
            user.TotpRecoveryCodes = left;
            return (true, true);
        }
        if (user.TotpSecret is null || Totp.Check(sealer.Open(user.TotpSecret), code, now, user.TotpLastStep) is not { } step)
        {
            return (false, false);
        }
        user.TotpLastStep = step;
        return (true, false);
    }

    /// <summary>Counts a wrong code as a wrong password, commits it and answers the error</summary>
    public static async Task<ProblemException> Fail(Write write, CustomUser user, DateTime now, ProblemException error,
        CancellationToken ct)
    {
        user.FailedLoginCount++;
        if (user.FailedLoginCount >= MaxFailedLogins)
        {
            user.FailedLoginCount = 0;
            user.LockedUntil = now.AddMinutes(15);
            SecurityLog.Event("account_locked", "userId", user.Id);
        }
        await write.Db.Sql.Update(user, ct);
        await write.Commit(ct);
        return error;
    }

    public static void Off(CustomUser user, DateTime now)
    {
        user.TotpSecret = null;
        user.TotpEnabledAt = null;
        user.TotpLastStep = 0;
        user.TotpRecoveryCodes = [];
        user.UpdatedAt = now;
    }

    /// <summary>
    /// Turns the second factor of the user off (an owner or the support, when the user lost the
    /// phone and the recovery codes) and ends every session of the user; 409 mfa_disabled when
    /// it was not on. In the write of the caller.
    /// </summary>
    public static async Task<CustomUser> Reset(AppDbContext db, Guid id, CancellationToken ct)
    {
        var user = (await db.Sql.List<CustomUser>(db.Sql.From<CustomUser>($"t.id = {id}").Push(" for update"), ct)).FirstOrDefault()
            ?? throw Problem.NotFound().ToException();
        if (user.TotpEnabledAt is null)
        {
            throw Problem.Conflict("mfa_disabled", "O segundo fator deste usuário não está ativo.").ToException();
        }
        var now = Clock.Now();
        Off(user, now);
        await db.Sql.Update(user, ct);
        await db.Sql.Execute($"update refresh_token set revoked_at = {now} where user_id = {id} and revoked_at is null", ct);
        return user;
    }

    /// <summary>
    /// Checks the state (pre: a 409), then the code (the code of the app only, with app; or a
    /// recovery code too), then runs apply on the user of the token, locked
    /// </summary>
    public static async Task<T?> Change<T>(IServiceProvider services, string code, bool app, Action<CustomUser> pre,
        Func<AppDbContext, CustomUser, Caller, DateTime, Task<T?>> apply, CancellationToken ct)
    {
        var caller = await services.GetRequiredService<Authenticator>().Caller();
        var db = services.GetRequiredService<AppDbContext>();
        await using var write = await services.GetRequiredService<Writes>().BeginGlobal(caller.UserId, ct);
        var now = Clock.Now();
        var user = await RefreshTokens.LockUser(db, caller.UserId, ct);
        if (user.LockedUntil > now)
        {
            throw Locked();
        }
        pre(user);
        if (app && RecoveryCodes.Is(code))
        {
            throw InvalidCode();
        }
        if (!Check(services.GetRequiredService<Sealer>(), user, code, now).Ok)
        {
            throw await Fail(write, user, now, InvalidCode(), ct);
        }
        var result = await apply(db, user, caller, now);
        await db.Sql.Update(user, ct);
        await write.Commit(ct);
        return result;
    }

    public static void RequireEnabled(CustomUser user)
    {
        if (user.TotpEnabledAt is null)
        {
            throw Problem.Conflict("mfa_disabled", "O segundo fator não está ativo.").ToException();
        }
    }

    public static async Task Notify(AppDbContext db, AppSettings settings, string? company, CustomUser user, string template,
        params (string Key, string Value)[] payload)
    {
        var values = new Dictionary<string, string> { ["name"] = user.Name, ["link"] = settings.WebUrl + "/account/security" };
        foreach (var (key, value) in payload)
        {
            values[key] = value;
        }
        await MailOutbox.Enqueue(db, string.IsNullOrEmpty(company) ? null : company, user.Email, template, values);
    }
}

/// <summary>
/// POST /v1/auth/mfa/verify: the challenge of the signin and a code of the app or a recovery code
/// give the tokens of the session. A wrong code → 401 invalid_code (and counts towards the lock);
/// a challenge expired → 401 token_expired
/// </summary>
public sealed class MfaVerifyEndpoint(AppDbContext db, Writes writes, JwtTokens jwt, Sealer sealer, TokenIssuer issuer,
    AppSettings settings) : Endpoint<MfaVerifyRequest, AuthResponse>
{
    public override void Configure()
    {
        Post("/v1/auth/mfa/verify");
    }

    public override async Task HandleAsync(MfaVerifyRequest request, CancellationToken ct)
    {
        var (userId, tenant, code) = await jwt.ValidateMfa(request.Challenge!);
        if (userId is not { } id)
        {
            throw Problem.Unauthorized(code, "O desafio expirou. Entre de novo com a senha.").ToException();
        }
        AuthResponse response;
        await using (var write = await writes.BeginGlobal(id, ct))
        {
            var now = Clock.Now();
            var user = (await db.Sql.List<CustomUser>(db.Sql.From<CustomUser>($"t.id = {id}").Push(" for update"), ct)).FirstOrDefault()
                ?? throw Problem.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.").ToException();
            if (user.LockedUntil > now)
            {
                throw SecondFactor.Locked();
            }
            if (user.TotpEnabledAt is null)
            {
                // Turned off since the password: the challenge is no longer of a second factor
                throw Problem.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.").ToException();
            }
            var (ok, recovery) = SecondFactor.Check(sealer, user, request.Code!, now);
            if (!ok)
            {
                throw await SecondFactor.Fail(write, user, now,
                    Problem.Unauthorized("invalid_code", "Código inválido ou já usado.").ToException(), ct);
            }
            user.FailedLoginCount = 0;
            user.LockedUntil = null;
            user.LastLoginAt = now;
            if (user.BlockedAt is not null)
            {
                throw AuthProblems.AccountBlocked();
            }
            var company = await SignIn.SignInEndpoint.ChooseCompany(db, user, tenant.Length > 0 ? tenant : null, ct);
            await db.Sql.Update(user, ct);
            (response, _) = await issuer.Issue(db, user, company, null, ClientInfo.Of(HttpContext), ct);
            if (recovery)
            {
                await SecondFactor.Notify(db, settings, company, user, "mfa_recovery_used",
                    ("left", user.TotpRecoveryCodes.Count.ToString(CultureInfo.InvariantCulture)));
            }
            await write.Commit(ct);
        }
        await Send.OkAsync(response, ct);
    }
}

/// <summary>GET /v1/auth/mfa: whether the second factor is on, since when and the recovery codes left</summary>
public sealed class MfaStatusEndpoint(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<MfaStatus>
{
    public override void Configure()
    {
        Get("/v1/auth/mfa");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var user = (await db.Sql.Find<CustomUser>(caller.UserId, ct))!;
        await Send.OkAsync(new MfaStatus(user.TotpEnabledAt is not null, user.TotpEnabledAt,
            user.TotpEnabledAt is null ? 0 : user.TotpRecoveryCodes.Count), ct);
    }
}

/// <summary>
/// POST /v1/auth/mfa/setup: a new secret and its otpauth:// URL for the QR code, kept until enable
/// confirms it; 409 mfa_enabled when it is on already
/// </summary>
public sealed class MfaSetupEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, Sealer sealer)
    : EndpointWithoutRequest<MfaSetup>
{
    public override void Configure()
    {
        Post("/v1/auth/mfa/setup");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var secret = Totp.NewSecret();
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var user = await RefreshTokens.LockUser(db, caller.UserId, ct);
            if (user.TotpEnabledAt is not null)
            {
                throw Problem.Conflict("mfa_enabled", "O segundo fator já está ativo.").ToException();
            }
            user.TotpSecret = sealer.Seal(secret);
            user.TotpLastStep = 0;
            await db.Sql.Update(user, ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(new MfaSetup(secret, Totp.Url(SecondFactor.Issuer, caller.Email, secret)), ct);
    }
}

/// <summary>
/// POST /v1/auth/mfa/enable: a code of the app from the secret of the setup turns the second
/// factor on; answers the recovery codes (shown once) and ends the other sessions
/// </summary>
public sealed class MfaEnableEndpoint(AppSettings settings) : Endpoint<MfaCodeRequest, MfaRecoveryCodes>
{
    public override void Configure()
    {
        Post("/v1/auth/mfa/enable");
    }

    public override async Task HandleAsync(MfaCodeRequest request, CancellationToken ct)
    {
        var codes = await SecondFactor.Change(HttpContext.RequestServices, request.Code!, app: true, user =>
        {
            if (user.TotpEnabledAt is not null)
            {
                throw Problem.Conflict("mfa_enabled", "O segundo fator já está ativo.").ToException();
            }
            if (user.TotpSecret is null)
            {
                throw Problem.Conflict("mfa_setup_required", "Comece pela leitura do QR code (setup).").ToException();
            }
        }, async (db, user, caller, now) =>
        {
            var (shown, hashes) = RecoveryCodes.New();
            user.TotpEnabledAt = now;
            user.TotpRecoveryCodes = hashes;
            await db.Sql.Update(user, ct);
            await RefreshTokens.RevokeUser(db, user.Id, caller.SessionId, ct);
            await SecondFactor.Notify(db, settings, caller.CompanyId, user, "mfa_enabled");
            return new MfaRecoveryCodes(shown);
        }, ct);
        await Send.OkAsync(codes!, ct);
    }
}

/// <summary>POST /v1/auth/mfa/disable: a code of the app or a recovery code turns it off</summary>
public sealed class MfaDisableEndpoint(AppSettings settings) : Endpoint<MfaCodeRequest>
{
    public override void Configure()
    {
        Post("/v1/auth/mfa/disable");
    }

    public override async Task HandleAsync(MfaCodeRequest request, CancellationToken ct)
    {
        await SecondFactor.Change<object>(HttpContext.RequestServices, request.Code!, app: false, SecondFactor.RequireEnabled,
            async (db, user, caller, now) =>
            {
                SecondFactor.Off(user, now);
                await SecondFactor.Notify(db, settings, caller.CompanyId, user, "mfa_disabled", ("by", "você mesmo"));
                return null;
            }, ct);
        await Send.NoContentAsync(ct);
    }
}

/// <summary>
/// POST /v1/auth/mfa/recovery-codes: a code of the app gives 10 new recovery codes, and the old
/// ones stop working
/// </summary>
public sealed class MfaRecoveryCodesEndpoint : Endpoint<MfaCodeRequest, MfaRecoveryCodes>
{
    public override void Configure()
    {
        Post("/v1/auth/mfa/recovery-codes");
    }

    public override async Task HandleAsync(MfaCodeRequest request, CancellationToken ct)
    {
        var codes = await SecondFactor.Change(HttpContext.RequestServices, request.Code!, app: true, SecondFactor.RequireEnabled,
            (_, user, _, _) =>
            {
                var (shown, hashes) = RecoveryCodes.New();
                user.TotpRecoveryCodes = hashes;
                return Task.FromResult<MfaRecoveryCodes?>(new MfaRecoveryCodes(shown));
            }, ct);
        await Send.OkAsync(codes!, ct);
    }
}
