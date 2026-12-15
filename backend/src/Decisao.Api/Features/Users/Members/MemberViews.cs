using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Members;

public static class MemberViews
{
    public static async Task<List<MemberResponse>> Of(AppDbContext db, IReadOnlyList<Member> list, CancellationToken ct)
    {
        var ids = list.Select(m => m.Row.UserId).Distinct().ToList();
        var providers = (await db.UserIdentities.AsNoTracking().Where(i => ids.Contains(i.UserId))
                .Select(i => new { i.UserId, i.Provider }).ToListAsync(ct))
            .ToLookup(i => i.UserId, i => i.Provider);
        var users = await db.CustomUsers.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new MemberUser(u.Id, u.Name, u.Email, u.TotpEnabledAt != null,
                u.SocialLoginDisabledAt == null, []), ct);
        foreach (var (id, user) in users.ToList())
        {
            users[id] = user with { SocialProviders = Common.Security.SocialVerifier.Providers.Where(providers[id].Contains).ToList() };
        }
        return list.Select(m => new MemberResponse(m.Row.Id, users.GetValueOrDefault(m.Row.UserId), m.Roles, m.Stores, m.Row.Status,
            m.Row.IsOwner, m.Row.JobTitle, m.Row.CommissionPercent, m.Row.DefaultStoreId, m.Row.JoinedAt)).ToList();
    }

    /// <summary>The membership as stored, after a write</summary>
    public static async Task<MemberResponse> One(AppDbContext db, Guid id, CancellationToken ct)
    {
        var member = await Memberships.Find(db, id, false, ct) ?? throw Problem.NotFound().ToException();
        return (await Of(db, [member], ct))[0];
    }
}
