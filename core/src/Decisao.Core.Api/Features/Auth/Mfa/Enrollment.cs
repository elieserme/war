using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private const string MfaIssuer = "Decisão";

    private static async Task<IResult> GetMfaStatusAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var json = await db.GlobalAsync(async (conn, ct2) =>
        {
            var cmd = conn.Sql("select totp_enabled_at, totp_recovery_codes from public.custom_user where id = $1");
            await using var r = await cmd.ExecuteReaderAsync([caller.UserId], cancellationToken: ct2);
            if (!await r.ReadAsync(ct2))
                throw ProblemException.NotFound();

            var enabledAt = r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0);
            var codes = r.IsDBNull(1) ? Array.Empty<string>() : r.GetFieldValue<string[]>(1);
            var enabled = enabledAt.HasValue;

            return new JsonObject
            {
                ["enabled"] = enabled,
                ["enabledAt"] = enabled ? AuthParitySupport.FormatInstant(enabledAt!.Value) : null,
                ["recoveryCodesLeft"] = enabled ? codes.Length : 0
            };
        }, ct);

        return AuthParitySupport.JsonResult(json);
    }

    private static async Task<IResult> SetupMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var secret = TotpHelper.GenerateSecretBase32();
        var sealedSecret = sealer.SealString(secret);

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_enabled", "O segundo fator já está ativo.");

            await tx.Sql("""
                update public.custom_user
                set totp_secret = $1, totp_last_step = 0, updated_at = $2
                where id = $3
                """).ExecuteAsync([sealedSecret, tx.Now, caller.UserId], ct);
            await tx.CommitAsync(ct);
        }

        var otpauthUrl = TotpHelper.BuildOtpAuthUri(MfaIssuer, caller.Email, secret);
        var response = new JsonObject
        {
            ["secret"] = secret,
            ["otpauthUrl"] = otpauthUrl
        };
        return AuthParitySupport.JsonResult(response);
    }

    private static async Task<IResult> EnableMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var code = AuthParitySupport.RequireNonBlankString(body, "code");

        string[] plainCodes;
        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_enabled", "O segundo fator já está ativo.");
            if (string.IsNullOrEmpty(user.TotpSecret))
                throw ProblemException.Conflict("mfa_setup_required", "Comece pela leitura do QR code (setup).");
            if (IsRecoveryCodeShape(code))
                throw InvalidMfaCodeException();

            var matchedStep = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
            if (!matchedStep.HasValue)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            var (shown, hashes) = GenerateRecoveryCodes();
            plainCodes = shown;

            await tx.Sql("""
                update public.custom_user
                set totp_enabled_at = $1,
                    totp_last_step = $2,
                    totp_recovery_codes = $3,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $1
                where id = $4
                """).ExecuteAsync([now, matchedStep.Value, hashes, user.Id], ct);

            await tx.Sql("""
                update public.refresh_token
                set revoked_at = $1
                where user_id = $2 and revoked_at is null and family_id is distinct from $3
                """).ExecuteAsync([now, user.Id, caller.SessionId.HasValue ? (object)caller.SessionId.Value : DBNull.Value], ct);

            await AuthParitySupport.EnqueueEmailAsync(tx, caller.CompanyId, user.Email, "mfa_enabled", new JsonObject
            {
                ["name"] = user.Name,
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["recoveryCodes"] = AuthParitySupport.ToJsonArray(plainCodes)
        });
    }

    private static async Task<IResult> DisableMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var code = AuthParitySupport.RequireNonBlankString(body, "code");

        await using (var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, caller.UserId, ct)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator não está ativo.");

            var check = VerifyTotpOrRecoveryCode(sealer, user, code, now);
            if (!check.Ok)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            await tx.Sql("""
                update public.custom_user
                set totp_secret = null,
                    totp_enabled_at = null,
                    totp_last_step = 0,
                    totp_recovery_codes = '{}',
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $1
                where id = $2
                """).ExecuteAsync([now, user.Id], ct);

            await AuthParitySupport.EnqueueEmailAsync(tx, caller.CompanyId, user.Email, "mfa_disabled", new JsonObject
            {
                ["name"] = user.Name,
                ["by"] = "você mesmo",
                ["link"] = settings.WebUrl + "/account/security"
            }, ct);

            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }
}
