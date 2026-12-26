using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> BlockUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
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
            var upd = conn.Sql("""
                update custom_user
                set blocked_at = $1, blocked_reason = $2, updated_at = $1
                where id = $3
                """, tx);
            if (await upd.ExecuteAsync([now, trimmed, id], tok) == 0)
                throw ProblemException.NotFound("Usuário não encontrado.");

            await RevokeUserRefreshTokensAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.blocked", "user", id.ToString(), new JsonObject { ["reason"] = trimmed }, now, tok);
            return true;
        }, ct);

        return await UserResultAsync(db, id, ct);
    }

    private static async Task<IResult> UnblockUserAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var upd = conn.Sql("""
                update custom_user
                set blocked_at = null, blocked_reason = null, updated_at = $1
                where id = $2
                """, tx);
            if (await upd.ExecuteAsync([now, id], tok) == 0)
                throw ProblemException.NotFound("Usuário não encontrado.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "user.unblocked", "user", id.ToString(), null, now, tok);
            return true;
        }, ct);

        return await UserResultAsync(db, id, ct);
    }
}
