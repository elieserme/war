using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

internal sealed record MemberInput(Guid[]? RoleIds, Guid[]? StoreIds, string? Status,
    string? JobTitle, decimal? CommissionPercent, Guid? DefaultStoreId);

internal sealed partial class AuthFlow
{
    /// <summary>Projects a membership with its assigned roles and store scope.</summary>
    private object Member(CompanyUser link, Account account, Guid[] stores) => new
    {
        id = link.UserId,
        user = new { account.Id, account.Name, account.Email, mfaEnabled = account.EnabledAt.HasValue,
            socialLoginEnabled = false, socialProviders = Array.Empty<string>() },
        roles = roles.Where(r => link.Roles.Contains(r.Code)).Select(r => new { r.Id, r.Code, r.Name }),
        storeIds = stores, status = link.Active ? "active" : "suspended", isOwner = link.Roles.Contains("owner"),
        link.JobTitle, link.CommissionPercent, link.DefaultStoreId, link.JoinedAt
    };

    /// <summary>Lists company members for directory administration.</summary>
    internal async Task<IResult> Members(Guid? id = null)
    {
        if (!Can("users.read")) return Refused();
        await DirectoryAccess();
        var query = from link in Scoped<CompanyUser>()
                    join account in db.Set<Account>() on link.UserId equals account.Id
                    where id == null || link.UserId == id
                    select new { link, account };
        var members = id == null
            ? await DirectoryRows(query.OrderBy(x => x.account.Name).ThenBy(x => x.link.UserId))
            : await query.ToArrayAsync(ct);
        var ids = members.Select(x => x.link.UserId).ToArray();
        var stores = (await Scoped<StoreUser>().Where(x => !x.Disabled && ids.Contains(x.UserId))
            .Select(x => new { x.UserId, x.StoreId }).ToArrayAsync(ct)).ToLookup(x => x.UserId, x => x.StoreId);
        var results = members.Select(x => Member(x.link, x.account, stores[x.link.UserId].ToArray()));
        return id == null ? Results.Ok(results) : results.FirstOrDefault() is { } item ? Results.Ok(item) : Missing();
    }

    /// <summary>Verifies that proposed roles and stores can be granted by this actor.</summary>
    private async Task<IResult?> ValidateGrant(Guid[]? roleIds, Guid[] stores)
    {
        if (roleIds == null || roleIds.Length == 0 || roles.Count(r => roleIds.Contains(r.Id)) != roleIds.Length)
            return Invalid("roleIds");
        if (roles.Any(r => roleIds.Contains(r.Id) && !CanDelegate(r))) return Refused();
        if (stores.Length > 0 && await AllowedStores().CountAsync(x => stores.Contains(x.Id), ct) != stores.Length)
            return Invalid("storeIds");
        if (!membership.AllStores && stores.Length == 0) return Refused();
        return null;
    }

    /// <summary>Changes access while preserving an active owner and enforcing seat limits.</summary>
    internal async Task<IResult> UpdateMember(Guid id, MemberInput input)
    {
        if (!Can("users.update")) return Refused();
        await DirectoryAccess();
        var link = await Scoped<CompanyUser>().SingleOrDefaultAsync(x => x.UserId == id, ct);
        if (link == null) return Missing();
        if (!Owner && (link.Permissions.Any(p => !Can(p)) || roles.Any(r => link.Roles.Contains(r.Code) && !CanDelegate(r)))) return Refused();
        var stores = input.StoreIds ?? [];
        if (await ValidateGrant(input.RoleIds, stores) is { } error) return error;
        if (input.Status is not ("active" or "suspended" or null)) return Invalid("status");
        if (input.CommissionPercent is < 0 or > 100) return Invalid("commissionPercent");
        if (input.JobTitle?.Length > 255) return Invalid("jobTitle");
        if (input.DefaultStoreId is Guid store && (stores.Length > 0 && !stores.Contains(store) ||
            !await AllowedStores().AnyAsync(x => x.Id == store, ct))) return Invalid("defaultStoreId");
        var codes = roles.Where(r => input.RoleIds!.Contains(r.Id)).Select(r => r.Code).ToArray();
        var active = input.Status != "suspended";
        if (link.Active && link.Roles.Contains("owner") && (!active || !codes.Contains("owner")) &&
            !await Scoped<CompanyUser>().AnyAsync(x => x.UserId != id && x.Active && x.Roles.Contains("owner"), ct))
            return Error(409, "last_owner");

        var existing = await Scoped<StoreUser>().Where(x => x.UserId == id).ToArrayAsync(ct);
        foreach (var row in existing) row.Disabled = !stores.Contains(row.StoreId);
        foreach (var added in stores.Except(existing.Select(x => x.StoreId)))
            db.Add(new StoreUser(id, link.TenantId, link.CompanyId, added));
        var updated = link with { Roles = codes, Active = active, AllStores = stores.Length == 0,
            JobTitle = input.JobTitle, DefaultStoreId = input.DefaultStoreId,
            CommissionPercent = input.CommissionPercent ?? 0,
            InvalidBefore = active ? link.InvalidBefore : DateTime.UtcNow };
        db.Entry(link).CurrentValues.SetValues(updated);
        var account = await db.Set<Account>().SingleAsync(x => x.Id == id, ct);
        return Results.Ok(Member(updated, account, stores));
    }
}
