using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> GetMeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.AuthenticateAsync(ctx, db, ct);
        var account = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                where id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.AccountId], cancellationToken: tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.Unauthorized("token_invalid", "Entre de novo.");
            return PlatformShared.ReadAccountView(r);
        }, ct);

        return PlatformShared.JsonOk(account);
    }

    private static async Task<IResult> ChangePasswordAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        CancellationToken ct)
    {
        var caller = await PlatformShared.AuthenticateAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var currentPassword = PlatformShared.GetString(body, "currentPassword");
        var newPassword = PlatformShared.GetString(body, "newPassword");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(currentPassword))
            errors.Add("currentPassword", "não deve estar em branco");
        if (newPassword is null)
            errors.Add("newPassword", "não deve ser nulo");
        else
        {
            foreach (var msg in PasswordHasher.PolicyErrors(newPassword, caller.Email))
                errors.Add("newPassword", msg);
        }
        errors.ThrowIfAny();

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select password_hash from platform_account where id = $1 for update", tx);
            var existingHash = await sel.ExecuteScalarAsync([caller.AccountId], tok) as string;
            if (existingHash is null || !await hasher.VerifyAsync(currentPassword!, existingHash, tok))
                throw ProblemException.Invalid("currentPassword", "Senha atual incorreta.");

            var nextHash = await hasher.HashAsync(newPassword!, tok);
            await conn.Sql("update platform_account set password_hash = $1, updated_at = $2, mfa_challenge = null, pending_totp_secret = null where id = $3", tx).ExecuteAsync([nextHash, now, caller.AccountId], tok);

            // Keep the current refresh family alive across password changes, including rotated tokens.
            if (caller.SessionId is { } sid)
            {
                var rev = conn.Sql("""
                    update platform_session
                    set revoked_at = $1
                    where account_id = $2
                      and revoked_at is null
                      and family_id <> coalesce(
                          (select family_id from platform_session where id = $3 or family_id = $3 limit 1),
                          $3)
                    """, tx);
                await rev.ExecuteAsync([now, caller.AccountId, sid], tok);
            }

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "password.changed", "account", caller.AccountId.ToString(), null, now, tok);
            return true;
        }, ct);

        return Results.NoContent();
    }
}
