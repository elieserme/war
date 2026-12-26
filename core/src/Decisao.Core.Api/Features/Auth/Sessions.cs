using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthParityEndpoints
{
    private static async Task<string> ChooseCompanyAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        Guid userId,
        string? lastTenantId,
        string? requestedTenantId,
        CancellationToken ct)
    {
        var companies = await GetActiveCompaniesAsync(conn, tx, userId, ct);
        if (companies.Length == 0)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        if (!string.IsNullOrWhiteSpace(requestedTenantId))
        {
            var normalized = DocumentValidator.NormalizeCnpj(requestedTenantId);
            if (!companies.Any(c => c.TenantId == normalized))
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            return normalized;
        }

        if (!string.IsNullOrWhiteSpace(lastTenantId) && companies.Any(c => c.TenantId == lastTenantId))
            return lastTenantId;

        return companies[0].TenantId;
    }

    private static async Task<AuthResponse> IssueSessionTokensAsync(
        HttpContext ctx,
        DbSession db,
        JwtService jwt,
        ImageService images,
        AppSettings settings,
        Guid userId,
        string companyId,
        Guid? existingFamilyId,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(string.Empty, userId, ct);

        var user = await FindFullUserByIdAsync(tx.Connection, tx.Transaction, userId, ct)
            ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");

        Guid membershipId;
        {
            var mCmd = tx.Sql(
            "select membership_id from public.user_company where user_id = $1 and (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and company_id = $2 and status = 'active'");
            var obj = await mCmd.ExecuteScalarAsync([userId, companyId], ct);
            if (obj is not Guid g)
                throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            membershipId = g;
        }

        var company = await FindCompanyRowAsync(tx.Connection, tx.Transaction, companyId, ct);
        if (company is null || company.Status == "cancelled")
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
        if (company.Status == "suspended")
            throw ProblemException.Forbidden("company_blocked", "O acesso a esta empresa está bloqueado. Fale com o suporte.");

        var access = await MembershipReader.ReadAccessAsync(tx.Connection, companyId, membershipId, ct, tx.Transaction);
        if (!access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var now = DateTimeOffset.UtcNow;
        var refreshToken = PasswordHasher.GenerateOpaqueToken();
        var refreshId = Guid.CreateVersion7();
        var sessionId = existingFamilyId ?? Guid.CreateVersion7();
        var refreshExpires = now.AddDays(settings.RefreshTokenTtlDays);
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);

        var ip = ExtractClientIp(ctx);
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

        var userSummary = new UserSummaryResponse
        {
            Id = user.Id,
            Name = user.Name,
            Email = user.Email,
            Phone = user.Phone,
            Locale = user.Locale,
            MfaEnabled = user.TotpEnabledAt.HasValue,
            AvatarUrl = images.UrlOf(user.AvatarPath),
            AvatarThumbUrl = images.ThumbUrlOf(user.AvatarPath)
        };

        var companySummary = AuthMapper.ToSummary(
            company,
            images.UrlOf(company.LogoPath),
            images.ThumbUrlOf(company.LogoPath));

        return new AuthResponse(
            AccessToken: accessToken,
            AccessTokenExpiresAt: AuthParitySupport.FormatInstant(accessExpires),
            RefreshToken: refreshToken,
            RefreshTokenExpiresAt: AuthParitySupport.FormatInstant(refreshExpires),
            User: userSummary,
            Company: companySummary,
            Roles: access.Roles,
            Permissions: access.VisiblePermissions(),
            Stores: stores,
            Companies: companies);
    }

    private static async Task<JsonObject> BuildMeResponseJsonAsync(
        DbSession db,
        ImageService images,
        CallerContext caller,
        CancellationToken ct)
    {
        return await db.GlobalAsync(async (conn, ct2) =>
        {
            var user = await FindFullUserByIdAsync(conn, null, caller.UserId, ct2)
                ?? throw ProblemException.Unauthorized("unauthorized", "Usuário não encontrado.");
            var company = await FindCompanyRowAsync(conn, null, caller.CompanyId, ct2)
                ?? throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");
            var companies = await GetActiveCompaniesAsync(conn, null, caller.UserId, ct2);

            var companiesArr = new JsonArray();
            foreach (var c in companies)
            {
                companiesArr.Add((JsonNode)new JsonObject
                {
                    ["tenantId"] = c.TenantId,
                    ["cnpj"] = c.Cnpj,
                    ["tradeName"] = c.TradeName,
                    ["roles"] = AuthParitySupport.ToJsonArray(c.Roles)
                });
            }

            var storesArr = new JsonArray();
            foreach (var s in await caller.Access.SessionStoresAsync(conn, null, ct2))
                storesArr.Add((JsonNode)JsonValue.Create(s.ToString())!);

            return new JsonObject
            {
                ["user"] = new JsonObject
                {
                    ["id"] = user.Id.ToString(),
                    ["name"] = user.Name,
                    ["email"] = user.Email,
                    ["phone"] = user.Phone,
                    ["locale"] = user.Locale,
                    ["mfaEnabled"] = user.TotpEnabledAt.HasValue,
                    ["avatarUrl"] = images.UrlOf(user.AvatarPath),
                    ["avatarThumbUrl"] = images.ThumbUrlOf(user.AvatarPath)
                },
                ["company"] = new JsonObject
                {
                    ["id"] = company.Id,
                    ["cnpj"] = company.Id,
                    ["legalName"] = company.LegalName,
                    ["tradeName"] = company.TradeName,
                    ["logoUrl"] = images.UrlOf(company.LogoPath),
                    ["logoThumbUrl"] = images.ThumbUrlOf(company.LogoPath)
                },
                ["roles"] = AuthParitySupport.ToJsonArray(caller.Access.Roles),
                ["permissions"] = AuthParitySupport.ToJsonArray(caller.Access.VisiblePermissions()),
                ["stores"] = storesArr,
                ["companies"] = companiesArr
            };
        }, ct);
    }

    private static string? ExtractClientIp(HttpContext ctx) =>
        ClientAddress.Read(ctx);
}
