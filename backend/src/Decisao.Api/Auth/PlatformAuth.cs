using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Decisao.Api.Common.Security;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Decisao.Api.Auth;

/// <summary>Authenticates platform requests without borrowing an ERP membership or its company scope.</summary>
internal sealed class PlatformBearer(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, NpgsqlDataSource source, TimeProvider clock) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>Resolves platform credentials independently of company sign-in.</summary>
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (header.Length != 71 || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();
        var hash = PlatformAuth.Hash(header[7..]);
        var now = clock.GetUtcNow().UtcDateTime;
        var account = await PlatformIdentity.Run(source, db =>
            (from session in db.Set<PlatformSession>()
             join user in db.Set<PlatformAccount>() on session.AccountId equals user.Id
             where session.AccessHash == hash && !session.Revoked && session.AccessExpiresAt > now &&
                 session.ExpiresAt > now && user.Active && user.LastStep >= 0
             select user).SingleOrDefaultAsync(Context.RequestAborted), Context.RequestAborted);
        if (account == null) return AuthenticateResult.Fail("Invalid platform session.");
        Context.Items[typeof(PlatformAccount)] = account;
        var identity = new ClaimsIdentity([new Claim("sub", account.Id.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}

/// <summary>Owns the independent platform sign-in, MFA and session lifecycle used by administrators.</summary>
internal sealed partial class PlatformAuth(NpgsqlDataSource source, IDataProtectionProvider provider, TimeProvider clock)
{
    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    internal const string Scheme = "platform-admin";
    private static readonly PasswordHasher<PlatformAccount> Passwords = new();
    private static readonly PlatformAccount Dummy = new() { Email = "", Name = "" };
    private static readonly string DummyHash = Passwords.HashPassword(Dummy, Token());
    private readonly IDataProtector protector = provider.CreateProtector("Decisao.Platform.Totp.v1");
    private sealed record Login(string Email, string Password);
    private sealed record VerifyInput(string Challenge, string Code);
    private sealed record ResetInput(string Email, string Reason);
    private sealed record PasswordInput(string CurrentPassword, string NewPassword);
    private sealed record RefreshInput(string RefreshToken);
    /// <summary>Generates a new opaque platform credential.</summary>
    private static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    /// <summary>Computes the stored lookup digest for a platform credential.</summary>
    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>Registers the platform authentication scheme and its dependencies.</summary>
    internal static void Register(WebApplicationBuilder builder)
    {
        builder.Services.AddScoped<PlatformAuth>();
        builder.Services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, PlatformBearer>(Scheme, _ => { });
        builder.Services.AddAuthorizationBuilder().AddPolicy(Scheme,
            p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
    }

    /// <summary>Maps platform sign-in and credential lifecycle endpoints.</summary>
    internal static void Map(WebApplication app)
    {
        app.MapGet("/v1/platform/audit", PlatformAuditQuery.Read).RequireAuthorization(Scheme);
        MapOperators(app);
        var routes = app.MapGroup("/v1/platform/auth").AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        routes.MapPost("/signin", (Login input, PlatformAuth auth, CancellationToken ct) =>
            auth.SignIn(input, ct)).RequireRateLimiting("login");
        routes.MapPost("/verify", (VerifyInput input, PlatformAuth auth, CancellationToken ct) =>
            auth.Verify(input, ct)).RequireRateLimiting("login");
        routes.MapPost("/recover", (VerifyInput input, PlatformAuth auth, CancellationToken ct) =>
            auth.Recover(input, ct)).RequireRateLimiting("login");
        routes.MapPost("/reset-factor", (ResetInput input, HttpContext http, PlatformAuth auth, CancellationToken ct) =>
            auth.Reset(input, http, ct)).RequireAuthorization(Scheme).RequireRateLimiting("login");
        routes.MapPut("/password", (PasswordInput input, HttpContext http, PlatformAuth auth, CancellationToken ct) =>
            auth.ChangePassword(input, http, ct)).RequireAuthorization(Scheme).RequireRateLimiting("login");
        routes.MapPost("/refresh", (RefreshInput input, PlatformAuth auth, CancellationToken ct) =>
            auth.Rotate(input, false, ct)).RequireRateLimiting("login");
        routes.MapPost("/signout", (RefreshInput input, PlatformAuth auth, CancellationToken ct) =>
            auth.Rotate(input, true, ct));
        routes.MapGet("/me", (HttpContext http) => Profile((PlatformAccount)http.Items[typeof(PlatformAccount)]!))
            .RequireAuthorization(Scheme);
    }

    /// <summary>Bootstraps the platform operator through the provisioning entry point.</summary>
    internal static Task Provision(NpgsqlDataSource source)
    {
        var email = Environment.GetEnvironmentVariable("PLATFORM_ADMIN_EMAIL");
        var name = Environment.GetEnvironmentVariable("PLATFORM_ADMIN_NAME");
        var password = Environment.GetEnvironmentVariable("PLATFORM_ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(email) || !MailAddress.TryCreate(email, out var address) ||
            address.Address != email || string.IsNullOrWhiteSpace(name) ||
            string.IsNullOrWhiteSpace(password) || password.Length is < 12 or > 256)
            throw new InvalidOperationException("Set platform administrator name, email and password (12-256 characters).");
        return Create(source, email, name, password);
    }

    /// <summary>Creates the initial platform account using the supplied database source.</summary>
    internal static Task Create(NpgsqlDataSource source, string email, string name, string password) =>
        PlatformIdentity.Run(source, db =>
        {
            var account = new PlatformAccount { Email = email.Trim().ToLowerInvariant(), Name = name.Trim() };
            account.PasswordHash = Passwords.HashPassword(account, password);
            db.Add(account);
            PlatformIdentity.Audit(db, account, "created");
            return Task.FromResult(true);
        }, default);

    /// <summary>Returns operator identity without password or factor material.</summary>
    private static object Profile(PlatformAccount account) => new {
        account.Id, account.Email, account.Name, role = "operator", status = account.Active ? "active" : "blocked", partnerId = (Guid?)null,
        mfaEnabled = account.LastStep >= 0, account.LastLoginAt, account.CreatedAt
    };

    /// <summary>Rejects an invalid platform credential without disclosing account details.</summary>
    private static IResult Denied() => Results.Problem(statusCode: 401, detail: "Credenciais inválidas ou expiradas.");

    /// <summary>Records a failed platform authentication attempt.</summary>
    private IResult Failure(AppDbContext db, PlatformAccount account)
    {
        if (++account.Failures >= 5)
        {
            account.LockedUntil = UtcNow.AddMinutes(15);
            account.Failures = 0;
            account.ChallengeHash = null;
        }
        PlatformIdentity.Audit(db, account, "authentication_failed");
        return Denied();
    }

    /// <summary>Checks the operator password before requesting the second factor.</summary>
    private Task<IResult> SignIn(Login input, CancellationToken ct) => PlatformIdentity.Run<IResult>(source, async db =>
    {
        if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrEmpty(input.Password) || input.Password.Length > 256)
            return Denied();
        var email = input.Email.Trim().ToLowerInvariant();
        var account = await db.Set<PlatformAccount>().FromSql(
            $"SELECT * FROM platform.account WHERE email = {email} FOR UPDATE").SingleOrDefaultAsync(ct);
        var valid = Passwords.VerifyHashedPassword(account ?? Dummy, account?.PasswordHash ?? DummyHash, input.Password);
        if (account == null || !account.Active || account.LockedUntil > UtcNow) return Denied();
        if (valid == PasswordVerificationResult.Failed) return Failure(db, account);
        if (account.RecoveryRequired) account.ProtectedSecret = null;
        PlatformIdentity.Audit(db, account, "challenge_created");
        return Challenge(account, account.LastStep < 0 && !account.RecoveryRequired);
    }, ct);

    /// <summary>Issues a platform challenge and prepares a protected secret when enrollment is required.</summary>
    private IResult Challenge(PlatformAccount account, bool setup)
    {
        var secret = setup ? Totp.NewSecret() : null;
        if (secret != null) account.ProtectedSecret = protector.Protect(secret);
        var challenge = Token();
        account.ChallengeHash = Hash(challenge);
        account.ChallengeExpiresAt = UtcNow.AddMinutes(5);
        return Results.Ok(new { step = setup ? "setup" : account.RecoveryRequired ? "recovery" : "totp",
            challenge, account.ChallengeExpiresAt, secret,
            otpauthUrl = secret == null ? null : Totp.Url("decisao.net admin", account.Email, secret) });
    }

    /// <summary>Invalidates outstanding sessions for this platform account.</summary>
    private static async Task RevokeSessions(AppDbContext db, Guid account, CancellationToken ct)
    {
        foreach (var session in await db.Set<PlatformSession>().Where(x => x.AccountId == account && !x.Revoked).ToListAsync(ct))
            session.Revoked = true;
    }

    /// <summary>Consumes a recovery code, revokes prior sessions and requires fresh authenticator enrollment.</summary>
    private Task<IResult> Recover(VerifyInput input, CancellationToken ct) => PlatformIdentity.Run<IResult>(source, async db =>
    {
        if (input.Challenge?.Length != 64) return Denied();
        var hash = Hash(input.Challenge);
        var account = await db.Set<PlatformAccount>().FromSql(
            $"SELECT * FROM platform.account WHERE challenge_hash = {hash} FOR UPDATE").SingleOrDefaultAsync(ct);
        var now = UtcNow;
        if (account == null || !account.Active || account.LockedUntil > now || !(account.ChallengeExpiresAt > now) ||
            (account.LastStep < 0 && account.ProtectedSecret != null)) return Denied();
        if (string.IsNullOrWhiteSpace(input.Code) || !RecoveryCodes.Take(account.Recovery, input.Code))
            return Failure(db, account);
        await RevokeSessions(db, account.Id, ct);
        account.LastStep = -1;
        account.RecoveryRequired = true;
        PlatformIdentity.Audit(db, account, "recovery_code_used");
        return Challenge(account, true);
    }, ct);

    /// <summary>Allows a different authorized operator to reset the target's second factor with a recorded reason.</summary>
    private Task<IResult> Reset(ResetInput input, HttpContext http, CancellationToken ct) => PlatformIdentity.Run<IResult>(source, async db =>
    {
        if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.Reason) ||
            input.Reason.Trim().Length > 500) return Results.UnprocessableEntity();
        var actor = (PlatformAccount)http.Items[typeof(PlatformAccount)]!;
        var email = input.Email.Trim().ToLowerInvariant();
        if (email == actor.Email) return Results.Forbid(authenticationSchemes: [Scheme]);
        // Lock both accounts in a consistent order so concurrent resets do not take the same locks in opposite order.
        var accounts = await db.Set<PlatformAccount>().FromSql(
            $"SELECT * FROM platform.account WHERE id = {actor.Id} OR email = {email} ORDER BY id FOR UPDATE").ToListAsync(ct);
        var access = Hash(http.Request.Headers.Authorization.ToString()[7..]);
        if (!accounts.Any(x => x.Id == actor.Id && x.Active && x.LastStep >= 0) ||
            !await db.Set<PlatformSession>().AnyAsync(x => x.AccountId == actor.Id && x.AccessHash == access &&
                !x.Revoked && x.AccessExpiresAt > UtcNow && x.ExpiresAt > UtcNow, ct)) return Denied();
        var target = accounts.SingleOrDefault(x => x.Email == email && x.Active);
        if (target == null) return Results.NotFound();
        if (target.LastStep < 0 && !target.RecoveryRequired) return Results.Conflict();
        await RevokeSessions(db, target.Id, ct);
        target.Recovery.Clear();
        target.RecoveryRequired = false;
        target.LastStep = -1;
        target.ProtectedSecret = null;
        target.ChallengeHash = null;
        target.ChallengeExpiresAt = null;
        db.SelectScope(db.Scope with { ActorId = target.Id });
        db.Add(new PlatformAudit(Ids.New(), target.Id, "factor_reset", UtcNow, actor.Id, input.Reason.Trim()));
        return Results.NoContent();
    }, ct);

    /// <summary>Changes the password while preserving only the authorized session.</summary>
    private Task<IResult> ChangePassword(PasswordInput input, HttpContext http, CancellationToken ct) =>
        PlatformIdentity.Run<IResult>(source, async db =>
        {
            var id = ((PlatformAccount)http.Items[typeof(PlatformAccount)]!).Id;
            var account = await db.Set<PlatformAccount>().FromSql(
                $"SELECT * FROM platform.account WHERE id = {id} FOR UPDATE").SingleAsync(ct);
            var access = Hash(http.Request.Headers.Authorization.ToString()[7..]);
            var now = UtcNow;
            var sessions = await db.Set<PlatformSession>().Where(x => x.AccountId == id &&
                !x.Revoked && x.ExpiresAt > now).ToListAsync(ct);
            var current = sessions.SingleOrDefault(x => x.AccessHash == access && x.AccessExpiresAt > now);
            if (current == null || !account.Active) return Denied();
            if (account.LockedUntil > now)
                return Results.Problem(statusCode: 429, detail: "Aguarde o fim do bloqueio para trocar a senha.");
            if (string.IsNullOrWhiteSpace(input.NewPassword) || input.NewPassword.Length is < 12 or > 256 ||
                input.NewPassword == input.CurrentPassword)
                return Results.Problem(statusCode: 422, detail: "Use uma nova senha de 12 a 256 caracteres.");
            if (string.IsNullOrEmpty(input.CurrentPassword) || input.CurrentPassword.Length > 256 ||
                Passwords.VerifyHashedPassword(account, account.PasswordHash, input.CurrentPassword) == PasswordVerificationResult.Failed)
            {
                Failure(db, account);
                return Results.Problem(statusCode: 422, detail: "Senha atual inválida.");
            }
            account.PasswordHash = Passwords.HashPassword(account, input.NewPassword);
            account.ChallengeHash = null;
            account.ChallengeExpiresAt = null;
            account.Failures = 0;
            account.LockedUntil = null;
            foreach (var session in sessions)
                if (session.Id != current.Id) session.Revoked = true;
            PlatformIdentity.Audit(db, account, "password_changed");
            return Results.NoContent();
        }, ct);

    /// <summary>Checks the operator's challenge and authenticator response before issuing a platform session.</summary>
    private Task<IResult> Verify(VerifyInput input, CancellationToken ct) => PlatformIdentity.Run<IResult>(source, async db =>
    {
        if (input.Challenge?.Length != 64) return Denied();
        var hash = Hash(input.Challenge);
        var account = await db.Set<PlatformAccount>().FromSql(
            $"SELECT * FROM platform.account WHERE challenge_hash = {hash} FOR UPDATE").SingleOrDefaultAsync(ct);
        var now = UtcNow;
        if (account == null || !account.Active || account.LockedUntil > now || account.ProtectedSecret == null ||
            !(account.ChallengeExpiresAt > now)) return Denied();
        var step = Totp.Check(protector.Unprotect(account.ProtectedSecret), input.Code ?? "", now, account.LastStep);
        if (step == null) return Failure(db, account);
        List<string>? recoveryCodes = null;
        if (account.LastStep < 0 || account.Recovery.Count == 0)
        {
            var generated = RecoveryCodes.New();
            account.Recovery = generated.Hashes;
            recoveryCodes = generated.Codes;
        }
        account.RecoveryRequired = false;
        account.LastStep = step.Value;
        account.LastLoginAt = now;
        account.Failures = 0;
        account.LockedUntil = null;
        account.ChallengeHash = null;
        account.ChallengeExpiresAt = null;
        PlatformIdentity.Audit(db, account, "mfa_verified");
        return Issue(db, account, Ids.New(), now.AddHours(8), recoveryCodes);
    }, ct);

    /// <summary>Issues credentials bound to a platform session.</summary>
    private IResult Issue(AppDbContext db, PlatformAccount account, Guid family, DateTime expires,
        List<string>? recoveryCodes = null)
    {
        var accessToken = Token();
        var refreshToken = Token();
        db.Add(new PlatformSession { AccountId = account.Id, FamilyId = family,
            AccessHash = Hash(accessToken), RefreshHash = Hash(refreshToken),
            AccessExpiresAt = UtcNow.AddMinutes(15), ExpiresAt = expires });
        return Results.Ok(new { accessToken, refreshToken, account = Profile(account), recoveryCodes });
    }

    /// <summary>Rotates a platform refresh grant or revokes it on logout.</summary>
    private Task<IResult> Rotate(RefreshInput input, bool logout, CancellationToken ct) =>
        PlatformIdentity.Run<IResult>(source, async db =>
        {
            if (input.RefreshToken?.Length != 64) return Denied();
            var hash = Hash(input.RefreshToken);
            var accountId = await db.Set<PlatformSession>().Where(x => x.RefreshHash == hash)
                .Select(x => x.AccountId).SingleOrDefaultAsync(ct);
            if (accountId == Guid.Empty) return Denied();
            var account = await db.Set<PlatformAccount>().FromSql(
                $"SELECT * FROM platform.account WHERE id = {accountId} FOR UPDATE").SingleAsync(ct);
            var session = await db.Set<PlatformSession>().SingleAsync(x => x.RefreshHash == hash, ct);
            if (session.ExpiresAt <= UtcNow) return Denied();
            if (logout || session.Revoked || !account.Active)
            {
                foreach (var active in await db.Set<PlatformSession>().Where(x => x.AccountId == account.Id &&
                    x.FamilyId == session.FamilyId && !x.Revoked).ToListAsync(ct)) active.Revoked = true;
                PlatformIdentity.Audit(db, account, logout ? "signed_out" : "session_revoked");
                return logout ? Results.NoContent() : Denied();
            }
            session.Revoked = true;
            PlatformIdentity.Audit(db, account, "session_rotated");
            return Issue(db, account, session.FamilyId, session.ExpiresAt);
        }, ct);
}
