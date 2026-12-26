using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private const int MaxFailedLogins = 5;

    private static async Task<IResult> SigninAsync(
        HttpContext ctx,
        DbSession db,
        PasswordHasher hasher,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var emailRaw = AuthParitySupport.GetOptionalString(body, "email") ?? string.Empty;
        var password = AuthParitySupport.GetOptionalString(body, "password") ?? string.Empty;
        var reqTenantId = AuthParitySupport.GetOptionalString(body, "tenantId");

        var errors = new ValidationErrors();
        if (string.IsNullOrWhiteSpace(emailRaw))
            errors.Add("email", "não deve estar em branco");
        if (string.IsNullOrEmpty(password))
            errors.Add("password", "não deve estar em branco");
        errors.ThrowIfAny();

        var email = DocumentValidator.NormalizeEmail(emailRaw);
        var now = DateTimeOffset.UtcNow;

        var user = await db.GlobalAsync(async (conn, token) => await FindUserByEmailAsync(conn, email, token), ct);
        if (user is null)
        {
            await hasher.VerifyDummyAsync(password, ct);
            throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
        }

        if (user.LockedUntil.HasValue && user.LockedUntil.Value > now)
            throw ProblemException.Unauthorized("account_locked", "Conta temporariamente bloqueada por excesso de tentativas.");

        var valid = await hasher.VerifyAsync(password, user.PasswordHash, ct);
        if (!valid)
        {
            var nextFailed = user.FailedLoginCount + 1;
            DateTimeOffset? lockedUntil = nextFailed >= MaxFailedLogins ? now.AddMinutes(15) : null;
            if (lockedUntil.HasValue) nextFailed = 0;
            await using var failTx = await db.BeginWriteAsync(string.Empty, user.Id, ct);
            await failTx.Sql("update public.custom_user set failed_login_count = $1, locked_until = $2 where id = $3").ExecuteAsync([nextFailed, lockedUntil.HasValue ? (object)lockedUntil.Value : DBNull.Value, user.Id], ct);
            // A rejected sign-in still counts toward the temporary lockout.
            await failTx.CommitAsync(ct);
            throw ProblemException.Unauthorized("invalid_credentials", "E-mail ou senha inválidos.");
        }

        if (user.Blocked)
            throw ProblemException.Forbidden("account_blocked", "Esta conta está bloqueada.");

        if (user.MfaEnabled)
        {
            var challenge = AuthParityEndpoints.IssueMfaChallengeForSignin(settings, user.Id, reqTenantId, now);
            return Results.Json(challenge, AppJsonContext.Default.JsonObject);
        }

        var newHash = PasswordHasher.NeedsRehash(user.PasswordHash)
            ? await hasher.HashAsync(password, ct)
            : user.PasswordHash;

        string targetTenant;
        await using (var tx = await db.BeginWriteAsync(string.Empty, user.Id, ct))
        {
            await tx.Sql("""
                update public.custom_user
                set password_hash = $1, failed_login_count = 0, locked_until = null, last_login_at = $2
                where id = $3
                """).ExecuteAsync([newHash, now, user.Id], ct);

            var companies = await GetActiveCompaniesAsync(tx.Connection, tx.Transaction, user.Id, ct);
            if (companies.Length == 0)
            {
                var blocked = tx.Sql("""
                    select exists (select 1 from public.user_company uc
                        join public.company c on c.id = uc.company_id
                        where uc.user_id = $1 and uc.status = 'active' and c.status = 'suspended')
                    """);
                if (await blocked.ExecuteScalarAsync([user.Id], ct) is true)
                    throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado.");
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            }

            if (!string.IsNullOrWhiteSpace(reqTenantId))
            {
                var requested = DocumentValidator.NormalizeCnpj(reqTenantId);
                if (!companies.Any(c => c.TenantId == requested))
                    throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
                targetTenant = requested;
            }
            else if (!string.IsNullOrWhiteSpace(user.LastTenantId) && companies.Any(c => c.TenantId == user.LastTenantId))
            {
                targetTenant = user.LastTenantId;
            }
            else
            {
                targetTenant = companies[0].TenantId;
            }

            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, user.Id, targetTenant, null, ct);
        return Results.Ok(response);
    }
}
