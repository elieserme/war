using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Users.Members;

public static class MemberViews
{
    public static async Task<List<MemberResponse>> Of(AppDbContext db, IReadOnlyList<Member> list, CancellationToken ct)
    {
        var ids = list.Select(m => m.Row.UserId).Distinct().ToArray();
        var providers = (await db.Sql.Rows($"select user_id, provider from user_identity where user_id = any({ids})",
                r => (UserId: r.GetGuid(0), Provider: r.GetString(1)), ct))
            .ToLookup(i => i.UserId, i => i.Provider);
        var users = (await db.Sql.Rows($"""
                select id, name, email, totp_enabled_at is not null, social_login_disabled_at is null from custom_user where id = any({ids})
                """, r => new MemberUser(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetBoolean(4), []), ct))
            .ToDictionary(u => u.Id);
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
