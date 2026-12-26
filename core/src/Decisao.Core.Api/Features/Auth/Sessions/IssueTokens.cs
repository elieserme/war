using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static Task<AuthResponse> IssueTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        CancellationToken ct) =>
        IssueTokensAsync(ctx, db, jwt, settings, images, userId, companyId, existingFamilyId, null, ct);

    private static async Task<AuthResponse> IssueTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        AppSettings settings,
        ImageService images,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        Guid? revokeFamilyId,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(string.Empty, userId, ct);

        var user = await FindUserByIdAsync(tx.Connection, tx.Transaction, userId, ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        Guid membershipId;
        {
            var mCmd = tx.Sql("select membership_id from public.user_company where user_id = $1 and (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and company_id = $2 and status = 'active'");
            var obj = await mCmd.ExecuteScalarAsync([userId, companyId], ct);
            if (obj is not Guid g)
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            membershipId = g;
        }

        var company = await FindCompanyByIdAsync(tx.Connection, tx.Transaction, companyId, ct);
        if (company is null || company.Status == "cancelled")
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
        if (company.Status == "suspended")
            throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.");

        var access = await MembershipReader.ReadAccessAsync(tx.Connection, companyId, membershipId, ct, tx.Transaction);
        if (!access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var now = DateTimeOffset.UtcNow;
        // Validate the destination first so a denied company switch keeps the current session usable.
        if (revokeFamilyId.HasValue)
        {
            var revOld = tx.Sql(
                "update public.refresh_token set revoked_at = $1 where user_id = $2 and family_id = $3 and revoked_at is null");
            await revOld.ExecuteAsync([now, userId, revokeFamilyId.Value], ct);
        }
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var refreshId = Guid.CreateVersion7();
        // Refresh stays in the same family. Sign-in and company switches start a new one.
        var sessionId = existingFamilyId ?? Guid.CreateVersion7();
        var refreshExpires = now.AddDays(settings.RefreshTokenTtlDays);
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        var ip = ClientAddress.Read(ctx);
        var userAgent = ctx.Request.Headers.UserAgent.FirstOrDefault();
        if (userAgent is not null && userAgent.Length > 500) userAgent = userAgent[..500];

        await tx.Sql("""
            insert into public.refresh_token (id, user_id, company_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9)
            """).ExecuteAsync([
            refreshId,
            userId,
            companyId,
            sessionId,
            PasswordHasher.HashOpaqueToken(refreshToken),
            refreshExpires,
            userAgent,
            ip,
            now
        ], ct);

        await tx.Sql("update public.custom_user set last_tenant_id = $1 where id = $2").ExecuteAsync([companyId, userId], ct);

        await tx.Sql("update public.company set last_access_at = $1, inactivity_warnings = 0 where id = $2").ExecuteAsync([now, companyId], ct);

        var accessToken = jwt.Issue(userId, user.Email, access.Roles, companyId, membershipId, sessionId, now, accessExpires);
        var companies = await GetActiveCompaniesAsync(tx.Connection, tx.Transaction, userId, ct);
        var stores = await access.SessionStoresAsync(tx.Connection, tx.Transaction, ct);

        await tx.CommitAsync(ct);

        return new AuthResponse(
            AccessToken: accessToken,
            AccessTokenExpiresAt: FormatInstant(accessExpires),
            RefreshToken: refreshToken,
            RefreshTokenExpiresAt: FormatInstant(refreshExpires),
            User: AuthMapper.ToSummary(user, images.UrlOf(user.AvatarPath), images.ThumbUrlOf(user.AvatarPath)),
            Company: AuthMapper.ToSummary(company, images.UrlOf(company.LogoPath), images.ThumbUrlOf(company.LogoPath)),
            Roles: access.Roles,
            Permissions: access.VisiblePermissions(),
            Stores: stores,
            Companies: companies);
    }
}
