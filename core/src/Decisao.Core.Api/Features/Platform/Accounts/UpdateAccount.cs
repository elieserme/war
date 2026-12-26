using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> UpdateAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var name = PlatformShared.GetString(body, "name");
        var errors = new ValidationErrors();
        PlatformShared.CheckText(errors, "name", name, 255);
        errors.ThrowIfAny();

        var trimmed = name!.Trim();
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var cmd = conn.Sql("""
                update platform_account
                set name = $1, updated_at = $2
                where id = $3
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, tx);

            JsonObject? view = null;
            await using (var r = await cmd.ExecuteReaderAsync([trimmed, now, id], cancellationToken: tok))
            {
                if (await r.ReadAsync(tok))
                    view = PlatformShared.ReadAccountView(r);
            }
            if (view is null)
                throw ProblemException.NotFound("Conta de plataforma não encontrada.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.updated", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }
}
