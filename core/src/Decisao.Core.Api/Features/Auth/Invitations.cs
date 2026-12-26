using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<IResult> GetInvitationAsync(string token, DbSession db, CancellationToken ct)
    {
        var tokenHash = PasswordHasher.HashOpaqueToken(token ?? string.Empty);
        var now = DateTimeOffset.UtcNow;

        var payload = await db.GlobalAsync(async (conn, ct2) =>
        {
            string companyId;
            string email;
            DateTimeOffset expiresAt;
            {
                var cmd = conn.Sql("""
                    select company_id, email, expires_at
                    from public.invitation
                    where token_hash = $1 and status = 'pending' and expires_at > $2
                    limit 1
                    """);
                await using var r = await cmd.ExecuteReaderAsync([tokenHash, now], cancellationToken: ct2);
                if (!await r.ReadAsync(ct2))
                    throw ProblemException.NotFound();
                companyId = r.GetString(0);
                email = r.GetString(1);
                expiresAt = r.GetFieldValue<DateTimeOffset>(2);
            }

            string? tradeName;
            {
                var cCmd = conn.Sql("select trade_name from public.company where id = $1");
                tradeName = await cCmd.ExecuteScalarAsync([companyId], ct2) as string;
            }
            if (tradeName is null)
                throw ProblemException.NotFound();

            bool hasAccount;
            {
                var uCmd = conn.Sql("select exists (select 1 from public.custom_user where email = $1)");
                hasAccount = (bool)(await uCmd.ExecuteScalarAsync([email], ct2))!;
            }

            return new JsonObject
            {
                ["companyName"] = tradeName,
                ["email"] = email,
                ["hasAccount"] = hasAccount,
                ["expiresAt"] = AuthParitySupport.FormatInstant(expiresAt)
            };
        }, ct);

        return AuthParitySupport.JsonResult(payload);
    }

    private static async Task<CallerContext?> MaybeAuthenticateAsync(HttpContext ctx, CancellationToken ct)
    {
        var authHeader = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return await AuthHelpers.AuthenticateAsync(ctx, ct);
        }
        catch (ProblemException ex) when (ex.Status == StatusCodes.Status401Unauthorized)
        {
            return null;
        }
    }
}
