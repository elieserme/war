using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> SignOutUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var chk = conn.Sql("select exists (select 1 from custom_user where id = $1)", tx);
            if (!(bool)(await chk.ExecuteScalarAsync([id], tok) ?? false))
                throw ProblemException.NotFound("Usuário não encontrado.");

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.signed_out", "user", id.ToString(), null, now, tok);
            return true;
        }, ct);

        return await UserResultAsync(db, id, ct);
    }

    // Platform actions on the user account revoke refresh tokens across all companies.
    private static async Task RevokeUserRefreshTokensAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid userId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await conn.Sql("update refresh_token set revoked_at = $1 where user_id = $2 and revoked_at is null", tx).ExecuteAsync([now, userId], ct);
    }
}
