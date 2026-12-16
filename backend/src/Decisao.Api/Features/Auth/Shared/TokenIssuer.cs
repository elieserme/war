using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>
/// Issues the tokens of a user in a company, inside a write: a refresh token (a new session,
/// or the next one of its family), the last company of the user, the company marked as in
/// use (its inactivity countdown starts over) and the access token with the roles
/// </summary>
public sealed class TokenIssuer(AppSettings settings, JwtTokens jwt, ImageUrls images)
{
    public async Task<(AuthResponse Response, Guid RefreshId)> Issue(AppDbContext db, CustomUser user, string company,
        Guid? family, ClientInfo client, CancellationToken ct)
    {
        var sql = db.Sql;
        var membership = (await sql.First<UserCompany>($"t.user_id = {user.Id} and t.company_id = {company} and t.status = 'active'", ct: ct))
            ?.MembershipId ?? throw AuthProblems.Inactive();
        var row = await sql.First<Company>($"t.id = {company}", ct: ct);
        if (row is null || row.Status == "cancelled")
        {
            throw AuthProblems.Inactive();
        }
        if (row.Status == "suspended")
        {
            throw AuthProblems.CompanyBlocked();
        }
        if (user.BlockedAt is not null)
        {
            throw AuthProblems.AccountBlocked();
        }
        var previous = (db.Tenant.TenantId, db.Tenant.ActorId);
        db.Tenant.Set(company, previous.ActorId);
        var access = await AccessCache.ReadAccess(db, company, membership);
        db.Tenant.Set(previous.TenantId, previous.ActorId);
        if (!access.Active)
        {
            throw AuthProblems.Inactive();
        }
        var now = Clock.Now();
        var refresh = OpaqueTokens.New();
        var refreshId = Ids.New();
        var session = family ?? Ids.New();
        var refreshExpires = now.AddDays(settings.RefreshTokenTtlDays);
        await sql.Insert(new RefreshToken
        {
            Id = refreshId,
            UserId = user.Id,
            CompanyId = company,
            FamilyId = session,
            TokenHash = OpaqueTokens.Hash(refresh),
            ExpiresAt = refreshExpires,
            UserAgent = client.UserAgent,
            Ip = client.Ip,
            CreatedAt = now,
        }, ct);
        user.LastTenantId = company;
        row.LastAccessAt = now;
        row.InactivityWarnings = 0;
        await sql.Execute($"update custom_user set last_tenant_id = {company} where id = {user.Id}", ct);
        await sql.Execute($"update company set last_access_at = {now}, inactivity_warnings = 0 where id = {company}", ct);
        var accessExpires = now.AddSeconds(settings.AccessTokenTtlSeconds);
        var token = jwt.Issue(user.Id, user.Email, access.Roles, company, membership, session, now, accessExpires);
        var companies = await ActiveCompanies(db, user.Id, ct);
        var response = new AuthResponse(token, accessExpires, refresh, refreshExpires, View(user),
            View(row),
            access.Roles, access.VisiblePermissions(), companies);
        return (response, refreshId);
    }

    public UserView View(CustomUser u) =>
        new(u.Id, u.Name, u.Email, u.Phone, u.Locale, u.TotpEnabledAt is not null, images.Url(u.AvatarPath), images.ThumbnailUrl(u.AvatarPath));

    public CompanyView View(Company c) =>
        new(c.Id, c.Id, c.LegalName, c.TradeName, images.Url(c.LogoPath), images.ThumbnailUrl(c.LogoPath));

    /// <summary>The active memberships of active companies, by trade name</summary>
    public static async Task<List<CompanyChoice>> ActiveCompanies(AppDbContext db, Guid user, CancellationToken ct)
    {
        return await db.Sql.Rows($"""
            select c.id, c.trade_name, u.roles from user_company u join company c on c.id = u.company_id
            where u.user_id = {user} and u.status = 'active' and c.status = 'active' order by c.trade_name, c.id
            """, r => new CompanyChoice(r.GetString(0), r.GetString(0), r.GetString(1), r.GetFieldValue<List<string>>(2)), ct);
    }
}
