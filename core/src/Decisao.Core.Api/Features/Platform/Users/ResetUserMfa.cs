using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> ResetUserMfaAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var reason = PlatformShared.GetString(body, "reason");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "reason", reason, 500);
        errors.ThrowIfAny();

        var trimmed = reason!.Trim();
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select name, email, totp_enabled_at from custom_user where id = $1 for update", tx);

            string userName, userEmail;
            bool mfaEnabled;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Usuário não encontrado.");
                userName = r.GetString(0);
                userEmail = r.GetString(1);
                mfaEnabled = !r.IsDBNull(2);
            }

            if (!mfaEnabled)
                throw ProblemException.Conflict("mfa_disabled", "A verificação em duas etapas não está ativa para este usuário.");

            var upd = conn.Sql("""
                update custom_user
                set totp_secret = null, totp_enabled_at = null, totp_last_step = 0, totp_recovery_codes = '{}', updated_at = $1
                where id = $2
                """, tx);
            await upd.ExecuteAsync([now, id], tok);

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);

            await PlatformShared.EnqueueMailAsync(conn, tx, null, userEmail, "mfa_disabled", new JsonObject
            {
                ["name"] = userName,
                ["by"] = "o suporte da plataforma",
                ["link"] = settings.WebUrl.TrimEnd('/') + "/account/security"
            }, now, tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.mfa_reset", "user", id.ToString(), new JsonObject { ["reason"] = trimmed }, now, tok);
            return true;
        }, ct);

        return await UserResultAsync(db, id, ct);
    }
}
