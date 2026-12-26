using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> VerifyTotpAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        JwtService jwt,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var challenge = PlatformShared.GetString(body, "challenge");
        var code = PlatformShared.GetString(body, "code");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(challenge))
            errors.Add("challenge", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(code))
            errors.Add("code", "não deve estar em branco");
        errors.ThrowIfAny();

        var (claims, errCode) = jwt.Validate(challenge!.Trim());
        if (claims is null || claims.CompanyId != PlatformShared.PlatformChallengeMarker ||
            claims.SessionId is not Guid challengeId || claims.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw ProblemException.Unauthorized(errCode ?? "token_invalid", "O tempo para o código acabou. Entre de novo.");
        }

        var ip = PlatformShared.ClientIp(ctx);
        var ua = PlatformShared.ClientUserAgent(ctx);

        var (response, failureError) = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var cmd = conn.Sql("""
                select id, email, name, role, status, partner_id, totp_secret, totp_enabled_at, totp_last_step,
                       failed_login_count, locked_until, last_login_at, created_at, pending_totp_secret
                from platform_account
                where id = $1 and mfa_challenge = $2
                for update
                """, tx);

            bool recovering;
            Guid id;
            string email, name, role, status;
            Guid? partnerId;
            string? sealedSecret;
            DateTimeOffset? totpEnabledAt, lockedUntil, lastLoginAt;
            long totpLastStep;
            int failedCount;
            DateTimeOffset createdAt;

            await using (var r = await cmd.ExecuteReaderAsync([claims.UserId, challengeId], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
                id = r.GetGuid(0);
                email = r.GetString(1);
                name = r.GetString(2);
                role = r.GetString(3);
                status = r.GetString(4);
                partnerId = r.IsDBNull(5) ? null : r.GetGuid(5);
                sealedSecret = r.IsDBNull(6) ? null : r.GetString(6);
                totpEnabledAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
                totpLastStep = r.GetInt64(8);
                failedCount = r.GetInt32(9);
                lockedUntil = r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10);
                lastLoginAt = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11);
                createdAt = r.GetFieldValue<DateTimeOffset>(12);
                recovering = !r.IsDBNull(13);
                if (recovering)
                {
                    sealedSecret = r.GetString(13);
                    totpLastStep = 0;
                }
            }

            if (string.IsNullOrEmpty(sealedSecret))
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            if (lockedUntil.HasValue && lockedUntil.Value > now)
                throw ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");
            if (!string.Equals(status, "active", StringComparison.Ordinal))
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

            string plainSecret;
            try
            {
                plainSecret = sealer.UnsealString(sealedSecret);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            }

            var matchedStep = VerifyTotpWithReplayGuard(plainSecret, code!, now, totpLastStep);
            if (!matchedStep.HasValue)
            {
                var nextFailed = failedCount + 1;
                DateTimeOffset? nextLocked = null;
                if (nextFailed >= PlatformShared.MaxFailedLogins)
                {
                    nextFailed = 0;
                    nextLocked = now.AddMinutes(15);
                }
                await conn.Sql("update platform_account set failed_login_count = $1, locked_until = $2, updated_at = $3 where id = $4", tx).ExecuteAsync([nextFailed, nextLocked, now, id], tok);

                // Commit failure counter before returning 401
                return (
                    Response: (JsonObject?)null,
                    Error: ProblemException.Unauthorized("invalid_code", "Código inválido. Confira o horário do celular e tente o próximo."));
            }

            var isSetup = recovering || !totpEnabledAt.HasValue;
            var effectiveEnabledAt = recovering ? now : totpEnabledAt ?? now;
            var (codes, hashes) = isSetup ? AuthParityEndpoints.GenerateRecoveryCodes() : (Array.Empty<string>(), Array.Empty<string>());

            var upd = conn.Sql("""
                update platform_account
                set totp_last_step = $1, totp_enabled_at = $2, failed_login_count = 0,
                    locked_until = null, last_login_at = $3, updated_at = $3,
                    mfa_challenge = null, totp_secret = coalesce(pending_totp_secret, totp_secret),
                    pending_totp_secret = null,
                    totp_recovery_codes = case when cardinality($5::text[]) > 0 then $5 else totp_recovery_codes end
                where id = $4
                """, tx);
            await upd.ExecuteAsync([matchedStep.Value, effectiveEnabledAt, now, id, hashes], tok);
            if (recovering)
                await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);

            var caller = new PlatformCaller(id, email, role, partnerId, null, ip);
            if (isSetup)
                await PlatformShared.WriteAuditAsync(conn, tx, caller, "mfa.enabled", "account", id.ToString(), null, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "signin", "account", id.ToString(), null, now, tok);

            var accountView = PlatformShared.BuildAccountView(id, email, name, role, status, partnerId, true, now, createdAt);
            var tokens = await IssueSessionTokensAsync(conn, tx, jwt, settings, id, email, role, Guid.CreateVersion7(), ip, ua, now, accountView, tok);
            if (isSetup)
                tokens["recoveryCodes"] = new JsonArray(codes.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
            return (Response: tokens, Error: (ProblemException?)null);
        }, ct);

        if (failureError is not null)
            throw failureError;

        return PlatformShared.JsonOk(response!);
    }

    private static long? VerifyTotpWithReplayGuard(string secretBase32, string rawCode, DateTimeOffset now, long lastStep)
    {
        var cleaned = new string(rawCode.Where(char.IsDigit).ToArray());
        if (cleaned.Length != TotpHelper.Digits)
            return null;
        if (!TotpHelper.TryDecodeBase32(secretBase32, out var key) || key.Length == 0)
            return null;

        var currentStep = now.ToUnixTimeSeconds() / TotpHelper.StepSeconds;
        var expectedBytes = Encoding.ASCII.GetBytes(cleaned);

        for (var offset = -1; offset <= 1; offset++)
        {
            var step = currentStep + offset;
            if (step <= lastStep)
                continue;
            var candidate = TotpHelper.ComputeTotp(key, step);
            var candidateBytes = Encoding.ASCII.GetBytes(candidate);
            if (CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
                return step;
        }

        return null;
    }
}
