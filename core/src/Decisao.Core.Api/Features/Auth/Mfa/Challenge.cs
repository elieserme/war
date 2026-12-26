using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static readonly TimeSpan MfaChallengeTtl = TimeSpan.FromMinutes(5);

    internal static JsonObject IssueMfaChallengeForSignin(AppSettings settings, Guid userId, string? tenant, DateTimeOffset now) =>
        SpecialJwtHelper.IssueMfaChallenge(settings, userId, tenant, now);

    private static async Task<IResult> VerifyMfaAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var challenge = AuthParitySupport.GetOptionalString(body, "challenge");
        var code = AuthParitySupport.GetOptionalString(body, "code");
        if (string.IsNullOrWhiteSpace(challenge))
            errors.Add("challenge", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(code))
            errors.Add("code", "não deve estar em branco");
        errors.ThrowIfAny();

        var (userId, requestedTenant, errorCode) = SpecialJwtHelper.ValidateMfaChallenge(settings, challenge!);
        if (!userId.HasValue)
            throw ProblemException.Unauthorized(errorCode ?? "token_invalid", "O desafio expirou. Entre de novo com a senha.");

        string chosenCompany;
        await using (var tx = await db.BeginWriteAsync(string.Empty, userId.Value, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, userId.Value, ct)
                ?? throw ProblemException.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();

            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Unauthorized("token_invalid", "O desafio não vale mais. Entre de novo com a senha.");

            var check = VerifyTotpOrRecoveryCode(sealer, user, code!, now);
            if (!check.Ok)
            {
                throw await RecordFailedAttemptAndThrowAsync(
                    tx, user, now,
                    ProblemException.Unauthorized("invalid_code", "Código inválido ou já usado."), ct);
            }

            if (user.BlockedAt.HasValue)
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.");

            chosenCompany = await ChooseCompanyAsync(
                tx.Connection, tx.Transaction, user.Id, user.LastTenantId,
                string.IsNullOrWhiteSpace(requestedTenant) ? null : requestedTenant, ct);

            await tx.Sql("""
                update public.custom_user
                set failed_login_count = 0,
                    locked_until = null,
                    last_login_at = $1,
                    totp_last_step = $2,
                    totp_recovery_codes = $3,
                    updated_at = $1
                where id = $4
                """).ExecuteAsync([now, check.NewLastStep, check.RemainingRecoveryHashes, user.Id], ct);

            if (check.UsedRecovery)
            {
                await AuthParitySupport.EnqueueEmailAsync(tx, chosenCompany, user.Email, "mfa_recovery_used", new JsonObject
                {
                    ["name"] = user.Name,
                    ["left"] = check.RemainingRecoveryHashes.Length.ToString(CultureInfo.InvariantCulture),
                    ["link"] = settings.WebUrl + "/account/security"
                }, ct);
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, userId.Value, chosenCompany, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse);
    }

    private static async Task<IResult> RegenerateRecoveryCodesAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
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
            if (!user.TotpEnabledAt.HasValue)
                throw ProblemException.Conflict("mfa_disabled", "O segundo fator não está ativo.");
            if (IsRecoveryCodeShape(code))
                throw InvalidMfaCodeException();

            var matchedStep = VerifyTotpWithReplayGuard(sealer, user.TotpSecret, code, now, user.TotpLastStep);
            if (!matchedStep.HasValue)
                throw await RecordFailedAttemptAndThrowAsync(tx, user, now, InvalidMfaCodeException(), ct);

            var (shown, hashes) = GenerateRecoveryCodes();
            plainCodes = shown;

            await tx.Sql("""
                update public.custom_user
                set totp_recovery_codes = $1,
                    totp_last_step = $2,
                    failed_login_count = 0,
                    locked_until = null,
                    updated_at = $3
                where id = $4
                """).ExecuteAsync([hashes, matchedStep.Value, now, user.Id], ct);
            await tx.CommitAsync(ct);
        }

        return AuthParitySupport.JsonResult(new JsonObject
        {
            ["recoveryCodes"] = AuthParitySupport.ToJsonArray(plainCodes)
        });
    }

    private static ProblemException MfaLockedException() =>
        ProblemException.Unauthorized("account_locked", "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.");

    private static ProblemException InvalidMfaCodeException() =>
        ProblemException.Invalid("code", "Código inválido ou já usado.");
}
