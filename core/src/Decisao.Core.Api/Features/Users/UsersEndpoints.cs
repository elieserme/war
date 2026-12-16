using System.Text.Json.Serialization;
using Dapper;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Users;

public sealed record PermissionItem(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("module")] string Module,
    [property: JsonPropertyName("description")] string Description);

public sealed record RoleRefDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name);

public sealed record MemberUserDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("mfaEnabled")] bool MfaEnabled);

public sealed record MembershipResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("user")] MemberUserDto? User,
    [property: JsonPropertyName("roles")] RoleRefDto[] Roles,
    [property: JsonPropertyName("storeIds")] Guid[] StoreIds,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("isOwner")] bool IsOwner,
    [property: JsonPropertyName("jobTitle")] string? JobTitle,
    [property: JsonPropertyName("commissionPercent")] decimal? CommissionPercent,
    [property: JsonPropertyName("defaultStoreId")] Guid? DefaultStoreId,
    [property: JsonPropertyName("joinedAt")] string JoinedAt);

public static class UsersEndpoints
{
    public static readonly ResourceSpec RoleSpec = new()
    {
        Entity = "Role",
        Table = "role",
        Permission = "roles",
        Fields =
        [
            new("code", "code", ColumnKind.Text, NotBlank: true, MaxLength: 50, Pattern: "[a-z0-9_]+", PatternMessage: "Use letras minúsculas, números e _."),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 100),
            new("description", "description", ColumnKind.Text, MaxLength: 500),
            new("isSystem", "is_system", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
        ],
        SearchJsonFields = ["code", "name"]
    };

    public static void MapUsersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapCrudResource("/v1/roles", RoleSpec, "Roles");

        routes.MapGet("/v1/permissions", ListPermissionsAsync)
            .WithTags("Roles")
            .WithSummary("List permission catalog (Dapper.AOT intercepted)");

        var users = routes.MapGroup("/v1/users").WithTags("Users");
        users.MapGet("", ListMembershipsAsync).WithSummary("List company memberships");
        users.MapGet("/{id:guid}", GetMembershipAsync).WithSummary("Get company membership by id");
    }

    [DapperAot]
    private static async Task<IResult> ListPermissionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await AuthHelpers.AuthenticateAndRequireAsync(ctx, "roles.read", ct);
        var items = await db.GlobalAsync(async (conn, _) =>
        {
            var rows = await conn.QueryAsync<PermissionItem>(
                "select code as Code, module as Module, description as Description from public.permission order by module, code");
            return rows.ToArray();
        }, ct);

        return Results.Ok(items);
    }

    private static async Task<IResult> ListMembershipsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var countCmd = new NpgsqlCommand("select count(*) from membership where tenant_id = $1", conn);
            countCmd.Parameters.AddWithValue(caller.CompanyId);
            var count = (long)(await countCmd.ExecuteScalarAsync(token))!;

            await using var pageCmd = new NpgsqlCommand("""
                select m.id, m.user_id, m.status, m.is_owner, m.job_title, m.commission_percent, m.default_store_id, m.joined_at,
                       u.name, u.email, (u.totp_enabled_at is not null)::boolean
                from membership m
                left join public.custom_user u on u.id = m.user_id
                where m.tenant_id = $1
                order by m.joined_at, m.id
                offset $2 limit $3
                """, conn);
            pageCmd.Parameters.AddWithValue(caller.CompanyId);
            pageCmd.Parameters.AddWithValue(paging.Offset);
            pageCmd.Parameters.AddWithValue(paging.Size);

            var rows = new List<(Guid Id, Guid UserId, string Status, bool IsOwner, string? JobTitle, decimal? Comm, Guid? DefaultStore, DateTimeOffset JoinedAt, MemberUserDto? User)>();
            await using (var r = await pageCmd.ExecuteReaderAsync(token))
            {
                while (await r.ReadAsync(token))
                {
                    var uid = r.GetGuid(1);
                    MemberUserDto? userDto = r.IsDBNull(8) ? null : new MemberUserDto(uid, r.GetString(8), r.GetString(9), r.GetBoolean(10));
                    rows.Add((
                        r.GetGuid(0),
                        uid,
                        r.GetString(2),
                        r.GetBoolean(3),
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetDecimal(5),
                        r.IsDBNull(6) ? null : r.GetGuid(6),
                        r.GetFieldValue<DateTimeOffset>(7),
                        userDto));
                }
            }

            if (rows.Count == 0)
                return (Array.Empty<MembershipResponse>(), count);

            var ids = rows.Select(x => x.Id).ToArray();
            var rolesByMember = await LoadMemberRolesAsync(conn, caller.CompanyId, ids, token);
            var storesByMember = await LoadMemberStoresAsync(conn, caller.CompanyId, ids, token);

            var result = rows.Select(x => new MembershipResponse(
                x.Id,
                x.User,
                rolesByMember.TryGetValue(x.Id, out var rl) ? [.. rl] : [],
                storesByMember.TryGetValue(x.Id, out var st) ? [.. st] : [],
                x.Status,
                x.IsOwner,
                x.JobTitle,
                x.Comm,
                x.DefaultStore,
                x.JoinedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"))).ToArray();

            return (result, count);
        }, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetMembershipAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        var item = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select m.id, m.user_id, m.status, m.is_owner, m.job_title, m.commission_percent, m.default_store_id, m.joined_at,
                       u.name, u.email, (u.totp_enabled_at is not null)::boolean
                from membership m
                left join public.custom_user u on u.id = m.user_id
                where m.tenant_id = $1 and m.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);

            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) return null;

            var uid = r.GetGuid(1);
            var userDto = r.IsDBNull(8) ? null : new MemberUserDto(uid, r.GetString(8), r.GetString(9), r.GetBoolean(10));
            var status = r.GetString(2);
            var isOwner = r.GetBoolean(3);
            var jobTitle = r.IsDBNull(4) ? null : r.GetString(4);
            var comm = r.IsDBNull(5) ? (decimal?)null : r.GetDecimal(5);
            var defStore = r.IsDBNull(6) ? (Guid?)null : r.GetGuid(6);
            var joinedAt = r.GetFieldValue<DateTimeOffset>(7);
            await r.DisposeAsync();

            var roles = await LoadMemberRolesAsync(conn, caller.CompanyId, [id], token);
            var stores = await LoadMemberStoresAsync(conn, caller.CompanyId, [id], token);

            return new MembershipResponse(
                id,
                userDto,
                roles.TryGetValue(id, out var rl) ? [.. rl] : [],
                stores.TryGetValue(id, out var st) ? [.. st] : [],
                status,
                isOwner,
                jobTitle,
                comm,
                defStore,
                joinedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"));
        }, ct);

        return item is null ? throw ProblemException.NotFound() : Results.Ok(item);
    }

    private static async Task<Dictionary<Guid, List<RoleRefDto>>> LoadMemberRolesAsync(NpgsqlConnection conn, string tenantId, Guid[] ids, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<RoleRefDto>>();
        await using var cmd = new NpgsqlCommand("""
            select mr.membership_id, r.id, r.code, r.name
            from membership_role mr
            join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
            where mr.tenant_id = $1 and mr.membership_id = any($2)
            order by r.code
            """, conn);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(ids);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(new RoleRefDto(r.GetGuid(1), r.GetString(2), r.GetString(3)));
        }
        return map;
    }

    private static async Task<Dictionary<Guid, List<Guid>>> LoadMemberStoresAsync(NpgsqlConnection conn, string tenantId, Guid[] ids, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<Guid>>();
        await using var cmd = new NpgsqlCommand("""
            select membership_id, store_id
            from membership_store
            where tenant_id = $1 and membership_id = any($2)
            order by store_id
            """, conn);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(ids);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(r.GetGuid(1));
        }
        return map;
    }
}
