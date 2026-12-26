using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Platform;

public sealed record PlatformChallenge(
    string Step,
    string Challenge,
    string ChallengeExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Secret,
    [property: JsonPropertyName("otpauthUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OtpAuthUrl);

public static partial class PlatformEndpoints
{
    private static async Task<IResult> SigninAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var emailRaw = PlatformShared.GetString(body, "email")?.Trim() ?? string.Empty;
        var password = PlatformShared.GetString(body, "password") ?? string.Empty;

        var errors = new ValidationErrors();
        if (!DocumentValidator.IsValidEmail(emailRaw))
            errors.Add("email", "E-mail inválido.");
        if (string.IsNullOrWhiteSpace(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(emailRaw);

        var (response, failureError) = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var cmd = conn.Sql("""
                select id, email, password_hash, role, status, failed_login_count, locked_until,
                       totp_secret, totp_enabled_at
                from platform_account
                where lower(email) = $1
                for update
                """, tx);

            Guid id;
            string accEmail, passwordHash, role, status;
            int failedCount;
            DateTimeOffset? lockedUntil, totpEnabledAt;
            string? sealedSecret;

            await using (var r = await cmd.ExecuteReaderAsync([email], cancellationToken: token))
            {
                if (!await r.ReadAsync(token))
                    return ((PlatformChallenge?)null, ProblemException.Unauthorized("invalid_credentials", "Credenciais inválidas."));
                id = r.GetGuid(0);
                accEmail = r.GetString(1);
                passwordHash = r.GetString(2);
                role = r.GetString(3);
                status = r.GetString(4);
                failedCount = r.GetInt32(5);
                lockedUntil = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6);
                sealedSecret = r.IsDBNull(7) ? null : r.GetString(7);
                totpEnabledAt = r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8);
            }

            var now = DateTimeOffset.UtcNow;
            if (lockedUntil.HasValue && lockedUntil.Value > now)
                return ((PlatformChallenge?)null, ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos."));
            if (status != "active")
                return ((PlatformChallenge?)null, ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada."));

            var valid = await hasher.VerifyAsync(password, passwordHash, token);
            if (!valid)
            {
                var nextFailed = failedCount + 1;
                DateTimeOffset? nextLock = null;
                if (nextFailed >= PlatformShared.MaxFailedLogins)
                {
                    nextFailed = 0;
                    nextLock = now.AddMinutes(15);
                }
                await conn.Sql("update platform_account set failed_login_count = $1, locked_until = $2, updated_at = $3 where id = $4", tx).ExecuteAsync([nextFailed, nextLock, now, id], token);
                return ((PlatformChallenge?)null, ProblemException.Unauthorized("invalid_credentials", "Credenciais inválidas."));
            }

            var challengeExp = now.AddMinutes(5);
            var challengeId = Guid.CreateVersion7();
            // A new sign-in supersedes any unverified recovery. Only setup may return a secret.
            string? secret = null;
            string? setupUrl = null;
            if (!totpEnabledAt.HasValue)
            {
                secret = SetupSecret(sealer, sealedSecret);
                setupUrl = TotpHelper.BuildOtpAuthUri("decisao.net admin", accEmail, secret);
                await conn.Sql("""
                    update platform_account
                    set mfa_challenge = $1, pending_totp_secret = null, totp_secret = $2, updated_at = $3
                    where id = $4
                    """, tx).ExecuteAsync([challengeId, sealer.SealString(secret), now, id], token);
            }
            else
            {
                await conn.Sql("""
                    update platform_account set mfa_challenge = $1, pending_totp_secret = null where id = $2
                    """, tx).ExecuteAsync([challengeId, id], token);
            }

            var challenge = jwt.Issue(
                userId: id,
                email: accEmail,
                roles: [$"platform:{role}"],
                companyId: PlatformShared.PlatformChallengeMarker,
                membershipId: id,
                sessionId: challengeId,
                issuedAt: now,
                expiresAt: challengeExp);

            var payload = new PlatformChallenge(totpEnabledAt.HasValue ? "totp" : "setup",
                challenge, PlatformShared.FormatInstant(challengeExp), secret, setupUrl);
            return (payload, (ProblemException?)null);
        }, ct);

        // Throw after commit so failed attempts contribute to the lockout threshold.
        if (failureError is not null)
            throw failureError;

        return Results.Json(response!, AppJsonContext.Default.PlatformChallenge);
    }

    private static string SetupSecret(SecretSealer sealer, string? sealedSecret)
    {
        if (string.IsNullOrEmpty(sealedSecret))
            return TotpHelper.GenerateSecretBase32();

        try
        {
            return sealer.UnsealString(sealedSecret);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            // Only an unconfirmed setup can replace unreadable enrollment data.
            return TotpHelper.GenerateSecretBase32();
        }
    }
}
