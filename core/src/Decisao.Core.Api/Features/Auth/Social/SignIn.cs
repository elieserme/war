using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<IResult> SocialSignInAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        ImageService images,
        IHttpClientFactory httpClientFactory,
        AppSettings settings,
        CancellationToken ct)
    {
        var req = await ParseSocialRequestAsync(ctx, ct);
        var identity = await SocialOidcVerifier.VerifyAsync(settings, httpClientFactory, req.Provider, req.IdToken, req.Nonce, ct);
        var displayName = SocialOidcVerifier.DisplayName(identity.Provider);

        var (foundUserId, alreadyLinked) = await db.GlobalAsync(async (conn, ct2) =>
        {
            {
                var idCmd = conn.Sql("select user_id from public.user_identity where provider = $1 and subject = $2 limit 1");
                var obj = await idCmd.ExecuteScalarAsync([identity.Provider, identity.Subject], ct2);
                if (obj is Guid g)
                    return ((Guid?)g, true);
            }

            if (identity.Email.Length > 0 && identity.EmailVerified)
            {
                var uCmd = conn.Sql("select id from public.custom_user where email = $1 limit 1");
                var obj = await uCmd.ExecuteScalarAsync([identity.Email], ct2);
                if (obj is Guid g)
                    return ((Guid?)g, false);
            }

            return ((Guid?)null, false);
        }, ct);

        if (!foundUserId.HasValue)
        {
            throw ProblemException.Unauthorized(
                "social_account_not_found",
                $"Não há conta com este e-mail {displayName}. Entre com o e-mail e a senha, ou crie a sua conta.");
        }

        string? chosenCompany = null;
        bool requireMfa = false;

        await using (var tx = await db.BeginWriteAsync(string.Empty, foundUserId.Value, ct))
        {
            var now = tx.Now;
            var user = await LockFullUserAsync(tx.Connection, tx.Transaction, foundUserId.Value, ct)
                ?? throw ProblemException.Unauthorized("social_account_not_found",
                    $"Não há conta com este e-mail {displayName}. Entre com o e-mail e a senha, ou crie a sua conta.");

            if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
                throw MfaLockedException();
            if (user.SocialLoginDisabledAt.HasValue)
                throw SocialDisabledException();
            if (user.BlockedAt.HasValue)
                throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada. Fale com o suporte.");

            if (alreadyLinked)
            {
                var touch = tx.Sql(
                    "update public.user_identity set last_used_at = $1 where provider = $2 and subject = $3");
                await touch.ExecuteAsync([now, identity.Provider, identity.Subject], ct);
            }
            else
            {
                bool hasProvider;
                {
                    var pCmd = tx.Sql(
                    "select exists (select 1 from public.user_identity where user_id = $1 and provider = $2)");
                    hasProvider = (bool)(await pCmd.ExecuteScalarAsync([user.Id, identity.Provider], ct))!;
                }

                if (hasProvider)
                {
                    throw ProblemException.Unauthorized(
                        "social_account_not_found",
                        $"Esta conta {displayName} não está conectada à sua conta. Entre com o e-mail e a senha, ou com a conta {displayName} conectada.");
                }

                string? mailCompany = null;
                try
                {
                    mailCompany = await ChooseCompanyAsync(tx.Connection, tx.Transaction, user.Id, user.LastTenantId, null, ct);
                }
                catch (ProblemException)
                {
                    // No active company: notification email goes without company_id
                }

                await InsertSocialIdentityAndNotifyAsync(tx, settings, mailCompany, user, identity, now, ct);
            }

            if (user.TotpEnabledAt.HasValue)
            {
                requireMfa = true;
                await tx.CommitAsync(ct);
            }
            else
            {
                chosenCompany = await ChooseCompanyAsync(tx.Connection, tx.Transaction, user.Id, user.LastTenantId, req.TenantId, ct);

                await tx.Sql("""
                    update public.custom_user
                    set failed_login_count = 0, locked_until = null, last_login_at = $1, updated_at = $1
                    where id = $2
                    """).ExecuteAsync([now, user.Id], ct);

                await tx.CommitAsync(ct);
            }
        }

        if (requireMfa)
        {
            var challenge = SpecialJwtHelper.IssueMfaChallenge(settings, foundUserId.Value, req.TenantId, DateTimeOffset.UtcNow);
            return AuthParitySupport.JsonResult(challenge);
        }

        var response = await IssueSessionTokensAsync(ctx, db, jwt, images, settings, foundUserId.Value, chosenCompany!, null, ct);
        return Results.Json(response, AppJsonContext.Default.AuthResponse);
    }

    private static ProblemException SocialDisabledException() =>
        ProblemException.Forbidden("social_login_disabled",
            "O login com Google e Apple está desativado nesta conta. Entre com o e-mail e a senha.");

    private static async Task<(string Provider, string IdToken, string? Nonce, string? TenantId)> ParseSocialRequestAsync(
        HttpContext ctx,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var errors = new ValidationErrors();
        var provider = AuthParitySupport.GetOptionalString(body, "provider");
        var idToken = AuthParitySupport.GetOptionalString(body, "idToken");
        var nonce = AuthParitySupport.GetOptionalString(body, "nonce");
        var tenantId = AuthParitySupport.GetOptionalString(body, "tenantId");

        if (string.IsNullOrWhiteSpace(provider))
            errors.Add("provider", "não deve estar em branco");
        if (string.IsNullOrWhiteSpace(idToken))
            errors.Add("idToken", "não deve estar em branco");
        else if (idToken.Length > 8192)
            errors.Add("idToken", "deve ter no máximo 8192 caracteres");
        if (nonce is not null && nonce.Length > 255)
            errors.Add("nonce", "deve ter no máximo 255 caracteres");

        errors.ThrowIfAny();
        return (provider!.Trim(), idToken!.Trim(), nonce, tenantId);
    }
}
