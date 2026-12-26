using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> BlockAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select role, status from platform_account where id = $1 for update", tx);

            string role, status;
            await using (var r = await sel.ExecuteReaderAsync([id], cancellationToken: tok))
            {
                if (!await r.ReadAsync(tok))
                    throw ProblemException.NotFound("Conta de plataforma não encontrada.");
                role = r.GetString(0);
                status = r.GetString(1);
            }

            if (id == caller.AccountId)
                throw ProblemException.Conflict("self", "Você não pode bloquear a própria conta.");

            if (role == PlatformShared.OperatorRole && status == "active")
            {
                var chkOther = conn.Sql("select exists (select 1 from platform_account where role = 'operator' and status = 'active' and id <> $1)", tx);
                if (!(bool)(await chkOther.ExecuteScalarAsync([id], tok) ?? false))
                    throw ProblemException.Conflict("last_operator", "A plataforma precisa de ao menos um operador ativo.");
            }

            var upd = conn.Sql("""
                update platform_account
                set status = 'blocked', updated_at = $1
                where id = $2
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, tx);

            JsonObject view;
            await using (var r = await upd.ExecuteReaderAsync([now, id], cancellationToken: tok))
            {
                await r.ReadAsync(tok);
                view = PlatformShared.ReadAccountView(r);
            }

            await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);
            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.blocked", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> UnblockAccountAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var upd = conn.Sql("""
                update platform_account
                set status = 'active', failed_login_count = 0, locked_until = null, updated_at = $1
                where id = $2
                returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                """, tx);

            JsonObject? view = null;
            await using (var r = await upd.ExecuteReaderAsync([now, id], cancellationToken: tok))
            {
                if (await r.ReadAsync(tok))
                    view = PlatformShared.ReadAccountView(r);
            }
            if (view is null)
                throw ProblemException.NotFound("Conta de plataforma não encontrada.");

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "account.unblocked", "account", id.ToString(), null, now, tok);
            return view;
        }, ct);

        return PlatformShared.JsonOk(updated);
    }
}
