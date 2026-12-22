using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> RecoverAsync(HttpContext ctx, DbSession db, SecretSealer sealer, JwtService jwt, CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var code = PlatformShared.GetString(body, "code");
        var (claims, _) = jwt.Validate(PlatformShared.GetString(body, "challenge") ?? "");
        if (claims?.CompanyId != PlatformShared.PlatformChallengeMarker || claims.SessionId is not Guid previous ||
            claims.ExpiresAt <= DateTimeOffset.UtcNow || string.IsNullOrWhiteSpace(code))
            throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");

        var result = await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            var now = DateTimeOffset.UtcNow;
            await using var lookup = new NpgsqlCommand("""
                select email, role, partner_id, totp_recovery_codes
                from platform_account
                where id = $1 and mfa_challenge = $2 and status = 'active'
                  and totp_enabled_at is not null and pending_totp_secret is null
                  and (locked_until is null or locked_until <= $3)
                for update
                """, conn, tx);
            lookup.Parameters.AddWithValue(claims.UserId);
            lookup.Parameters.AddWithValue(previous);
            lookup.Parameters.AddWithValue(now);
            string email, role;
            Guid? partner;
            string[] codes;
            await using (var reader = await lookup.ExecuteReaderAsync(token))
            {
                if (!await reader.ReadAsync(token))
                    throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
                email = reader.GetString(0);
                role = reader.GetString(1);
                partner = reader.IsDBNull(2) ? null : reader.GetGuid(2);
                codes = reader.GetFieldValue<string[]>(3);
            }

            var hash = AuthParityEndpoints.HashRecoveryCode(code);
            if (!codes.Contains(hash, StringComparer.Ordinal))
            {
                await using var fail = new NpgsqlCommand("""
                    update platform_account
                    set failed_login_count = (failed_login_count + 1) % $1,
                        locked_until = case when failed_login_count + 1 >= $1 then $2 else null end,
                        updated_at = $3 where id = $4
                    """, conn, tx);
                fail.Parameters.AddWithValue(PlatformShared.MaxFailedLogins);
                fail.Parameters.AddWithValue(now.AddMinutes(15));
                fail.Parameters.AddWithValue(now);
                fail.Parameters.AddWithValue(claims.UserId);
                await fail.ExecuteNonQueryAsync(token);
                return (JsonObject?)null;
            }

            // A chave anterior continua ativa se a configuração do novo autenticador for abandonada.
            var secret = TotpHelper.GenerateSecretBase32();
            var next = Guid.CreateVersion7();
            await using var save = new NpgsqlCommand("""
                update platform_account
                set pending_totp_secret = $1, mfa_challenge = $2,
                    totp_recovery_codes = array_remove(totp_recovery_codes, $3), updated_at = $4
                where id = $5
                """, conn, tx);
            save.Parameters.AddWithValue(sealer.SealString(secret));
            save.Parameters.AddWithValue(next);
            save.Parameters.AddWithValue(hash);
            save.Parameters.AddWithValue(now);
            save.Parameters.AddWithValue(claims.UserId);
            await save.ExecuteNonQueryAsync(token);
            var caller = new PlatformCaller(claims.UserId, email, role, partner, null, PlatformShared.ClientIp(ctx));
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "mfa.recovery.started", "account", claims.UserId.ToString(), null, now, token);
            var expiry = now.AddMinutes(5);
            return new JsonObject
            {
                ["step"] = "setup",
                ["challenge"] = jwt.Issue(userId: claims.UserId, email: email, roles: [$"platform:{role}"],
                    companyId: PlatformShared.PlatformChallengeMarker, membershipId: claims.UserId, sessionId: next,
                    issuedAt: now, expiresAt: expiry),
                ["challengeExpiresAt"] = expiry.ToString("O"),
                ["secret"] = secret,
                ["otpauthUrl"] = TotpHelper.BuildOtpAuthUri("decisao.net admin", email, secret)
            };
        }, ct);
        return PlatformShared.JsonOk(result ?? throw ProblemException.Unauthorized("invalid_code", "Código de recuperação inválido."));
    }
}
