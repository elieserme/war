using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static Task<IResult> DisableUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetUserSocialLoginAsync(ctx, id, enable: false, db, settings, ct);

    private static Task<IResult> EnableUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        AppSettings settings,
        CancellationToken ct) =>
        SetUserSocialLoginAsync(ctx, id, enable: true, db, settings, ct);

    private static async Task<IResult> SetUserSocialLoginAsync(
        HttpContext ctx,
        Guid id,
        bool enable,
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
            var sel = conn.Sql("select name, email, social_login_disabled_at from custom_user where id = $1 for update", tx);

            string userName, userEmail;
            bool isDisabled;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Usuário não encontrado.");
                userName = r.GetString(0);
                userEmail = r.GetString(1);
                isDisabled = !r.IsDBNull(2);
            }

            if (enable)
            {
                if (!isDisabled)
                    throw ProblemException.Conflict("social_login_enabled", "O login com Google e Apple já está ativo para este usuário.");

                var upd = conn.Sql("""
                    update custom_user
                    set social_login_disabled_at = null, social_login_disabled_by = null, updated_at = $1
                    where id = $2
                    """, tx);
                await upd.ExecuteAsync([now, id], tok);
            }
            else
            {
                if (isDisabled)
                    throw ProblemException.Conflict("social_login_disabled", "O login com Google e Apple deste usuário já está desativado.");

                var upd = conn.Sql("""
                    update custom_user
                    set social_login_disabled_at = $1, social_login_disabled_by = 'platform', updated_at = $1
                    where id = $2
                    """, tx);
                await upd.ExecuteAsync([now, id], tok);

                await conn.Sql("delete from user_identity where user_id = $1", tx).ExecuteAsync([id], tok);

                await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            }

            await PlatformShared.EnqueueMailAsync(
                conn,
                tx,
                null,
                userEmail,
                enable ? "social_login_enabled" : "social_login_disabled",
                new JsonObject
                {
                    ["name"] = userName,
                    ["by"] = "o suporte da plataforma",
                    ["link"] = settings.WebUrl.TrimEnd('/') + "/account/security"
                },
                now,
                tok);

            await PlatformShared.WriteAuditAsync(
                conn,
                tx,
                caller,
                enable ? "user.social_login_enabled" : "user.social_login_disabled",
                "user",
                id.ToString(),
                new JsonObject { ["reason"] = trimmed },
                now,
                tok);
            return true;
        }, ct);

        return await UserResultAsync(db, id, ct);
    }
}
