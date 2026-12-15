using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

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
        var membership = await db.UserCompanies.AsNoTracking()
            .Where(u => u.UserId == user.Id && u.CompanyId == company && u.Status == "active")
            .Select(u => (Guid?)u.MembershipId).FirstOrDefaultAsync(ct)
            ?? throw AuthProblems.Inactive();
        var row = await db.Companies.FirstOrDefaultAsync(c => c.Id == company, ct);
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
        db.RefreshTokens.Add(new RefreshToken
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
        });
        user.LastTenantId = company;
        row.LastAccessAt = now;
        row.InactivityWarnings = 0;
        await db.SaveChangesAsync(ct);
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
        var rows = await db.UserCompanies.AsNoTracking()
            .Where(u => u.UserId == user && u.Status == "active")
            .Join(db.Companies.Where(c => c.Status == "active"), u => u.CompanyId, c => c.Id,
                (u, c) => new { c.Id, c.TradeName, u.Roles })
            .OrderBy(c => c.TradeName).ThenBy(c => c.Id)
            .ToListAsync(ct);
        return rows.Select(r => new CompanyChoice(r.Id, r.Id, r.TradeName, r.Roles)).ToList();
    }
}
