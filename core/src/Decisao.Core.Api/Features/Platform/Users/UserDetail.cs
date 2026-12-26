using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> GetUserAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        return await UserResultAsync(db, id, ct);
    }

    private static async Task<IResult> UserResultAsync(DbSession db, Guid id, CancellationToken ct) =>
        PlatformShared.JsonOk(await db.ReadGlobalAsync((conn, token) => LoadUserDetailAsync(conn, id, token), ct));

    private static async Task<JsonObject> LoadUserDetailAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        JsonObject view;
        long sessions;
        {
            // Token rotation creates several rows per session. Count only distinct active families.
            var cmd = conn.Sql($"""
                select {UserColumns},
                       (select count(distinct family_id) from refresh_token
                        where user_id = u.id and revoked_at is null and expires_at > $2)
                from custom_user u
                where u.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id, DateTimeOffset.UtcNow], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Usuário não encontrado.");
            view = ReadUserView(r);
            sessions = r.GetInt64(12);
        }

        var memberships = new JsonArray();
        {
            var mCmd = conn.Sql("""
                select c.id, c.trade_name, c.status, uc.status, uc.roles
                from user_company uc
                join company c on c.id = uc.company_id
                where uc.user_id = $1
                order by c.trade_name
                """);
            await using var r = await mCmd.ExecuteReaderAsync([id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var rolesArr = new JsonArray();
                if (!r.IsDBNull(4))
                {
                    foreach (var role in r.GetFieldValue<string[]>(4))
                        rolesArr.Add((JsonNode?)JsonValue.Create(role));
                }
                memberships.Add((JsonNode)new JsonObject
                {
                    ["companyId"] = r.GetString(0),
                    ["tradeName"] = r.GetString(1),
                    ["companyStatus"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["roles"] = rolesArr
                });
            }
        }

        view["sessions"] = sessions;
        view["memberships"] = memberships;
        return view;
    }
}
