using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> RefreshAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var refreshToken = PlatformShared.GetString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken.Trim());
        var ip = PlatformShared.ClientIp(ctx);
        var ua = PlatformShared.ClientUserAgent(ctx);

        var (response, error) = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var cmd = conn.Sql("""
                select s.id, s.account_id, s.family_id, s.expires_at, s.revoked_at,
                       a.email, a.name, a.role, a.status, a.partner_id, a.totp_enabled_at, a.last_login_at, a.created_at
                from platform_session s
                join platform_account a on a.id = s.account_id
                where s.token_hash = $1
                for update of s
                """, tx);

            Guid sessionId, accountId, familyId;
            DateTimeOffset expiresAt;
            DateTimeOffset? revokedAt;
            string email, name, role, status;
            Guid? partnerId;
            bool mfaEnabled;
            DateTimeOffset? lastLoginAt;
            DateTimeOffset createdAt;

            await using (var r = await cmd.ExecuteReaderAsync([tokenHash], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));

                sessionId = r.GetGuid(0);
                accountId = r.GetGuid(1);
                familyId = r.GetGuid(2);
                expiresAt = r.GetFieldValue<DateTimeOffset>(3);
                revokedAt = r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4);
                email = r.GetString(5);
                name = r.GetString(6);
                role = r.GetString(7);
                status = r.GetString(8);
                partnerId = r.IsDBNull(9) ? null : r.GetGuid(9);
                mfaEnabled = !r.IsDBNull(10);
                lastLoginAt = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11);
                createdAt = r.GetFieldValue<DateTimeOffset>(12);
            }

            if (revokedAt.HasValue)
            {
                // Return the error after commit so reuse revokes the entire refresh family.
                await conn.Sql("update platform_session set revoked_at = $1 where family_id = $2 and revoked_at is null", tx).ExecuteAsync([now, familyId], tok);
                return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));
            }

            if (expiresAt <= now || !string.Equals(status, "active", StringComparison.Ordinal))
                return ((JsonObject?)null, ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo."));

            await conn.Sql("update platform_session set revoked_at = $1 where id = $2", tx).ExecuteAsync([now, sessionId], tok);

            var accountView = PlatformShared.BuildAccountView(accountId, email, name, role, status, partnerId, mfaEnabled, lastLoginAt, createdAt);
            var tokens = await IssueSessionTokensAsync(conn, tx, jwt, settings, accountId, email, role, familyId, ip, ua, now, accountView, tok);
            return (tokens, (ProblemException?)null);
        }, ct);

        if (error is not null)
            throw error;

        return PlatformShared.JsonOk(response!);
    }

    private static async Task<IResult> SignoutAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var refreshToken = PlatformShared.GetString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(refreshToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken.Trim());
        var now = DateTimeOffset.UtcNow;

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var cmd = conn.Sql("""
                update platform_session
                set revoked_at = $1
                where revoked_at is null
                  and family_id in (select family_id from platform_session where token_hash = $2)
                """, tx);
            await cmd.ExecuteAsync([now, tokenHash], tok);
            return true;
        }, ct);

        return Results.NoContent();
    }

    private static async Task<JsonObject> IssueSessionTokensAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        JwtService jwt,
        AppSettings settings,
        Guid accountId,
        string email,
        string role,
        Guid familyId,
        string? ip,
        string? userAgent,
        DateTimeOffset now,
        JsonObject accountView,
        CancellationToken ct)
    {
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var tokenHash = PasswordHasher.HashOpaqueToken(refreshToken);
        var refreshExpires = now + PlatformShared.RefreshTtl;
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        var ins = conn.Sql("""
            insert into platform_session (id, account_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8)
            """, tx);
        await ins.ExecuteAsync([
            Guid.CreateVersion7(),
            accountId,
            familyId,
            tokenHash,
            refreshExpires,
            userAgent,
            ip,
            now
        ], ct);

        // A rotation replaces the token row, but the family remains the JWT session identity.
        var accessToken = jwt.Issue(
            userId: accountId,
            email: email,
            roles: [$"platform:{role}"],
            companyId: PlatformShared.PlatformTenantMarker,
            membershipId: accountId,
            sessionId: familyId,
            issuedAt: now,
            expiresAt: accessExpires);

        return new JsonObject
        {
            ["accessToken"] = accessToken,
            ["accessTokenExpiresAt"] = PlatformShared.FormatInstant(accessExpires),
            ["refreshToken"] = refreshToken,
            ["refreshTokenExpiresAt"] = PlatformShared.FormatInstant(refreshExpires),
            ["account"] = accountView,
        };
    }
}
