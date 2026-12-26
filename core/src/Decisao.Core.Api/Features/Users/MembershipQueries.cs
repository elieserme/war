using System.Globalization;
using Dapper;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    internal sealed record MemberPage(Guid TenantId, Guid CompanyUuid, long Skip, long Take, CancellationToken CancellationToken);
    internal sealed record MemberKey(Guid TenantId, Guid CompanyUuid, Guid Id, CancellationToken CancellationToken);
    internal sealed record MemberRow(Guid Id, Guid UserId, string Status, bool IsOwner, string? JobTitle,
        decimal Commission, Guid? DefaultStoreId, DateTime JoinedAt, string? Name, string? Email,
        bool MfaEnabled, bool SocialEnabled, Guid[] StoreIds, string[] Providers)
    {
        internal MembershipResponse ToResponse(RoleRefDto[] roles) => new(
            Id, Name is null ? null : new MemberUserDto(UserId, Name, Email!, MfaEnabled, SocialEnabled, Providers),
            roles, StoreIds, Status, IsOwner, JobTitle, Math.Round(Commission, 4, MidpointRounding.ToEven).ToString("F4", CultureInfo.InvariantCulture),
            DefaultStoreId, JoinedAt.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
    }

    private const string MemberSql = """
        select m.id, m.user_id as UserId, m.status, m.is_owner as IsOwner, m.job_title as JobTitle,
               coalesce(m.commission_percent, 0) as Commission, m.default_store_id as DefaultStoreId,
               m.joined_at as JoinedAt, u.name, u.email, u.totp_enabled_at is not null as MfaEnabled,
               u.social_login_disabled_at is null as SocialEnabled,
               array(select ms.store_id from membership_store ms
                     where ms.tenant_id = m.tenant_id and ms.company_uuid = m.company_uuid
                       and ms.membership_id = m.id and ms.deleted_at is null order by ms.store_id) as StoreIds,
               array(select distinct i.provider from public.user_identity i
                     where i.user_id = m.user_id and i.provider in ('google', 'apple')
                     order by i.provider desc) as Providers
        from membership m
        left join public.custom_user u on u.id = m.user_id
        where m.tenant_id = @TenantId and m.company_uuid = @CompanyUuid and m.deleted_at is null
        """;

    [DapperAot]
    private static async Task<IResult> ListMembershipsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var count = await conn.Sql("""
                select count(*) from membership
                where tenant_id = $1 and company_uuid = $2 and deleted_at is null
                """).ExecuteScalarAsync<long>([caller.TenantId, caller.CompanyUuid], token);
            var page = new MemberPage(caller.TenantId, caller.CompanyUuid, paging.Offset, paging.Size, token);
            var rows = (await conn.QueryAsync<MemberRow>(MemberSql + " order by m.joined_at, m.id offset @Skip limit @Take", page)).AsList();
            if (rows.Count == 0) return (Array.Empty<MembershipResponse>(), count);
            var roles = await LoadMemberRolesAsync(conn, caller, rows.Select(row => row.Id).ToArray(), token);
            return (rows.Select(row => row.ToResponse(roles[row.Id].ToArray())).ToArray(), count);
        }, ct);
        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetMembershipAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        return await MembershipResultAsync(db, caller, id, ct);
    }

    // Reads and successful writes share the projection. Each endpoint checks its own permission.
    [DapperAot]
    private static async Task<IResult> MembershipResultAsync(DbSession db, CallerContext caller, Guid id, CancellationToken ct)
    {
        var item = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var key = new MemberKey(caller.TenantId, caller.CompanyUuid, id, token);
            var row = await conn.QuerySingleOrDefaultAsync<MemberRow>(MemberSql + " and m.id = @Id", key)
                ?? throw ProblemException.NotFound();
            var roles = await LoadMemberRolesAsync(conn, caller, [id], token);
            return row.ToResponse(roles[id].ToArray());
        }, ct);
        return Results.Ok(item);
    }

    internal sealed record MemberRolesKey(Guid TenantId, Guid CompanyUuid, Guid[] Members, CancellationToken CancellationToken);
    internal sealed record MemberRole(Guid MemberId, Guid Id, string Code, string Name);

    [DapperAot]
    private static async Task<ILookup<Guid, RoleRefDto>> LoadMemberRolesAsync(
        NpgsqlConnection conn, CallerContext caller, Guid[] ids, CancellationToken ct)
    {
        var roles = await conn.QueryAsync<MemberRole>("""
            select mr.membership_id as MemberId, r.id, r.code, r.name
            from membership_role mr
            join active_role r on r.tenant_id = mr.tenant_id and r.company_uuid = mr.company_uuid and r.id = mr.role_id
            where mr.tenant_id = @TenantId and mr.company_uuid = @CompanyUuid
              and mr.membership_id = any(@Members) and mr.deleted_at is null
            order by r.code
            """, new MemberRolesKey(caller.TenantId, caller.CompanyUuid, ids, ct));
        return roles.ToLookup(r => r.MemberId, r => new RoleRefDto(r.Id, r.Code, r.Name));
    }
}
