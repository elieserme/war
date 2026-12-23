using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> ResetAccountMfaAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var updated = await db.WriteGlobalAsync((conn, tx, token) =>
            ResetAuthenticatorAsync(conn, tx, caller, id, null, token), ct);
        return PlatformShared.JsonOk(updated);
    }

    private static async Task<IResult> ResetFactorAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var email = AuthParitySupport.OptionalString(body, "email")?.Trim().ToLowerInvariant();
        var reason = AuthParitySupport.OptionalString(body, "reason")?.Trim();
        if (string.IsNullOrEmpty(email) || email.Length > 255)
            throw ProblemException.Invalid("email", "Informe o e-mail da conta.");
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
            throw ProblemException.Invalid("reason", "Informe uma justificativa de até 500 caracteres.");

        await db.WriteGlobalAsync(async (conn, tx, token) =>
        {
            await using var find = new NpgsqlCommand("""
                select id from platform_account
                where email = $1 and role = 'operator' and status = 'active' for update
                """, conn, tx);
            find.Parameters.AddWithValue(email);
            if (await find.ExecuteScalarAsync(token) is not Guid id)
                throw ProblemException.NotFound("Operador ativo não encontrado.");
            if (id == caller.AccountId)
                throw ProblemException.Conflict("self", "Solicite a redefinição a outro operador.");
            return await ResetAuthenticatorAsync(conn, tx, caller, id, new JsonObject { ["reason"] = reason }, token);
        }, ct);
        return Results.NoContent();
    }

    private static async Task<JsonObject> ResetAuthenticatorAsync(NpgsqlConnection conn, NpgsqlTransaction tx,
        PlatformCaller caller, Guid id, JsonObject? data, CancellationToken tok)
    {
        var now = DateTimeOffset.UtcNow;
        await using var upd = new NpgsqlCommand("""
            update platform_account
            set totp_secret = null, totp_enabled_at = null, totp_last_step = 0, updated_at = $1,
                totp_recovery_codes = '{}', pending_totp_secret = null, mfa_challenge = null
            where id = $2
            returning id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
            """, conn, tx);
        upd.Parameters.AddWithValue(now);
        upd.Parameters.AddWithValue(id);

        JsonObject? view = null;
        await using (var r = await upd.ExecuteReaderAsync(tok))
        {
            if (await r.ReadAsync(tok))
                view = PlatformShared.ReadAccountView(r);
        }
        if (view is null)
            throw ProblemException.NotFound("Conta de plataforma não encontrada.");

        await PlatformShared.EndAccountSessionsAsync(conn, tx, id, now, tok);
        await PlatformShared.WriteAuditAsync(conn, tx, caller, "mfa.reset", "account", id.ToString(), data, now, tok);
        return view;
    }
}
