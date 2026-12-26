using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> BlockCompanyAsync(
        HttpContext ctx,
        string id,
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
            var sel = conn.Sql("select status from company where id = $1 for update", tx);
            var status = await sel.ExecuteScalarAsync([id], tok) as string;
            if (status is null)
                throw ProblemException.NotFound("Empresa não encontrada.");
            if (status == "cancelled")
                throw ProblemException.Conflict("company_cancelled", "A empresa foi cancelada.");

            var upd = conn.Sql("""
                update company
                set status = 'suspended', blocked_at = $1, blocked_reason = $2, updated_at = $1
                where id = $3
                """, tx);
            await upd.ExecuteAsync([now, trimmed, id], tok);

            // A company suspension must not revoke access to the user’s other companies.
            await conn.Sql("update refresh_token set revoked_at = $1 where company_id = $2 and revoked_at is null", tx).ExecuteAsync([now, id], tok);

            var data = new JsonObject { ["reason"] = trimmed };
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.blocked", "company", id, data, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }

    private static async Task<IResult> UnblockCompanyAsync(
        HttpContext ctx,
        string id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select status from company where id = $1 for update", tx);
            var status = await sel.ExecuteScalarAsync([id], tok) as string;
            if (status is null)
                throw ProblemException.NotFound("Empresa não encontrada.");
            if (status == "cancelled")
                throw ProblemException.Conflict("company_cancelled", "A empresa foi cancelada.");

            var upd = conn.Sql("""
                update company
                set status = 'active', blocked_at = null, blocked_reason = null, updated_at = $1
                where id = $2
                """, tx);
            await upd.ExecuteAsync([now, id], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "company.unblocked", "company", id, null, now, tok);
            return true;
        }, ct);

        return await CompanyResultAsync(db, id, ct);
    }
}
