using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

internal sealed record PlatformCaller(
    Guid AccountId,
    string Email,
    string Role,
    Guid? PartnerId,
    Guid? SessionId,
    string? Ip);

internal static partial class PlatformShared
{
    public const string PlatformTenantMarker = "__platform__";
    public const string PlatformChallengeMarker = "__platform_challenge__";
    public const string OperatorRole = "operator";
    public const string PartnerRole = "partner";
    public const int MaxFailedLogins = 5;
    public static readonly TimeSpan RefreshTtl = TimeSpan.FromHours(12);

    public static async Task<PlatformCaller> AuthenticateAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw ProblemException.Unauthorized("unauthorized", "Autenticação necessária.");

        var token = auth[7..].Trim();
        if (token.Length == 0)
            throw ProblemException.Unauthorized("unauthorized", "Autenticação necessária.");

        var jwt = ctx.RequestServices.GetRequiredService<JwtService>();
        var (claims, errCode) = jwt.Validate(token);
        if (claims is null || !string.Equals(claims.CompanyId, PlatformTenantMarker, StringComparison.Ordinal))
            throw ProblemException.Unauthorized(errCode ?? "token_invalid", "Token de acesso inválido ou expirado.");

        var now = DateTimeOffset.UtcNow;
        // Blocking an account or revoking its session must invalidate an unexpired JWT.
        var state = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("""
                select a.email, a.role, a.partner_id, a.status,
                       exists (
                           select 1 from platform_session s
                           where s.account_id = a.id
                             and ($2::uuid is null or s.id = $2 or s.family_id = $2)
                             and s.revoked_at is null
                             and s.expires_at > $3
                       )
                from platform_account a
                where a.id = $1
                """);

            await using var r = await cmd.ExecuteReaderAsync([
                claims.UserId,
                PgSql.Typed(NpgsqlDbType.Uuid, claims.SessionId),
                now
            ], cancellationToken: tok);
            if (!await r.ReadAsync(tok))
                return (Found: false, Email: string.Empty, Role: string.Empty, PartnerId: (Guid?)null, Status: string.Empty, Live: false);

            return (
                Found: true,
                Email: r.GetString(0),
                Role: r.GetString(1),
                PartnerId: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2),
                Status: r.GetString(3),
                Live: r.GetBoolean(4));
        }, ct);

        if (!state.Found || !state.Live)
            throw ProblemException.Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.");

        if (!string.Equals(state.Status, "active", StringComparison.Ordinal))
            throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

        ctx.Items["Decisao.PlatformActor"] = claims.UserId;
        return new PlatformCaller(
            claims.UserId,
            state.Email,
            state.Role,
            state.PartnerId,
            claims.SessionId,
            ClientIp(ctx));
    }

    public static async Task<PlatformCaller> RequireOperatorAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthenticateAsync(ctx, db, ct);
        if (!string.Equals(caller.Role, OperatorRole, StringComparison.Ordinal))
            throw ProblemException.Forbidden("forbidden", "Só para operadores da plataforma.");
        return caller;
    }

    public static async Task<(PlatformCaller Caller, Guid PartnerId)> RequirePartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthenticateAsync(ctx, db, ct);
        if (!string.Equals(caller.Role, PartnerRole, StringComparison.Ordinal) || caller.PartnerId is not { } partnerId)
            throw ProblemException.Forbidden("forbidden", "Só para parceiros da plataforma.");
        return (caller, partnerId);
    }

    public static string? ClientIp(HttpContext ctx)
    {
        var ip = ClientAddress.Read(ctx);
        return string.IsNullOrEmpty(ip) ? null : ip;
    }

    public static string? ClientUserAgent(HttpContext ctx)
    {
        var ua = ctx.Request.Headers.UserAgent.ToString();
        if (ua.Length == 0) return null;
        return ua.Length > 500 ? ua[..500] : ua;
    }

    public static string OriginBase(HttpContext ctx) => $"{ctx.Request.Scheme}://{ctx.Request.Host}";
}
