using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> SwitchTenantAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var tenantId = AuthParitySupport.GetOptionalString(body, "tenantId");
        if (string.IsNullOrWhiteSpace(tenantId))
            throw ProblemException.Invalid("tenantId", "não deve estar em branco");

        // An unexpired access token can outlive a sign-out or password change.
        if (caller.SessionId.HasValue)
        {
            var alive = await db.GlobalAsync(async (conn, token) =>
            {
                var check = conn.Sql("select exists (select 1 from public.refresh_token where user_id = $1 and family_id = $2 and revoked_at is null and expires_at > now())");
                return (bool)(await check.ExecuteScalarAsync([caller.UserId, caller.SessionId.Value], token))!;
            }, ct);
            if (!alive)
                throw ProblemException.Unauthorized("token_invalid", "Sessão encerrada. Entre de novo.");
        }

        var target = DocumentValidator.NormalizeCnpj(tenantId);
        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, caller.UserId, target, existingFamilyId: null, revokeFamilyId: caller.SessionId, ct);
        return Results.Ok(response);
    }
}
