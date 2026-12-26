using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> RefreshAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        CancellationToken ct)
    {
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var rawToken = AuthParitySupport.GetOptionalString(body, "refreshToken");
        if (string.IsNullOrWhiteSpace(rawToken))
            throw ProblemException.Invalid("refreshToken", "não deve estar em branco");

        var hash = PasswordHasher.HashOpaqueToken(rawToken);
        Guid userId;
        string companyId;
        Guid familyId;

        await using (var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct))
        {
            var cmd = tx.Sql("""
                select id, user_id, company_id, family_id, expires_at, revoked_at
                from public.refresh_token
                where token_hash = $1
                for update
                """);

            Guid tokenId = Guid.Empty;
            DateTimeOffset expiresAt = default;
            DateTimeOffset? revokedAt = null;
            var found = false;
            userId = Guid.Empty;
            companyId = string.Empty;
            familyId = Guid.Empty;

            await using (var reader = await cmd.ExecuteReaderAsync([hash], cancellationToken: ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    found = true;
                    tokenId = reader.GetGuid(0);
                    userId = reader.GetGuid(1);
                    companyId = reader.GetString(2);
                    familyId = reader.GetGuid(3);
                    expiresAt = reader.GetFieldValue<DateTimeOffset>(4);
                    revokedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5);
                }
            }

            if (!found)
                throw ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.");

            if (revokedAt.HasValue)
            {
                // A replay invalidates every successor in this family, but leaves other devices signed in.
                await tx.Sql("update public.refresh_token set revoked_at = now() where family_id = $1 and revoked_at is null").ExecuteAsync([familyId], ct);
                await tx.CommitAsync(ct);
                throw ProblemException.Unauthorized("token_invalid", "Sessão inválida. Entre de novo.");
            }

            if (expiresAt <= DateTimeOffset.UtcNow)
                throw ProblemException.Unauthorized("token_expired", "Sessão expirada. Entre de novo.");

            await tx.Sql("update public.refresh_token set revoked_at = now() where id = $1").ExecuteAsync([tokenId], ct);
            await tx.CommitAsync(ct);
        }

        var response = await IssueTokensAsync(ctx, db, jwt, settings, images, userId, companyId, familyId, ct);
        return Results.Ok(response);
    }
}
