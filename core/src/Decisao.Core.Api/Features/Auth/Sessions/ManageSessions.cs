using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Auth;

public static partial class AuthEndpoints
{
    private static async Task<IResult> SignoutAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);
        var refreshToken = AuthParitySupport.GetOptionalString(body, "refreshToken");

        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var hash = PasswordHasher.HashOpaqueToken(refreshToken);
            await tx.Sql("""
                update public.refresh_token
                set revoked_at = now()
                where family_id = (select family_id from public.refresh_token where token_hash = $1 and user_id = $2 limit 1)
                  and revoked_at is null
                """).ExecuteAsync([hash, caller.UserId], ct);
        }
        else if (caller.SessionId.HasValue)
        {
            await tx.Sql("""
                update public.refresh_token
                set revoked_at = now()
                where family_id = $1 and user_id = $2 and revoked_at is null
                """).ExecuteAsync([caller.SessionId.Value, caller.UserId], ct);
        }
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListSessionsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var sessions = await db.GlobalAsync(async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select t.family_id, t.company_id, coalesce(c.trade_name, ''),
                       (select min(s.created_at) from public.refresh_token s where s.user_id = t.user_id and s.family_id = t.family_id)::timestamptz as started_at,
                       t.created_at, t.expires_at, coalesce(t.user_agent, ''), coalesce(t.ip, '')
                from public.refresh_token t
                left join public.company c on c.id = t.company_id
                where t.user_id = $1 and t.revoked_at is null and t.expires_at > now()
                order by t.created_at desc
                """);

            var list = new List<SessionResponse>();
            await using var reader = await cmd.ExecuteReaderAsync([caller.UserId], cancellationToken: token);
            while (await reader.ReadAsync(token))
            {
                var familyId = reader.GetGuid(0);
                list.Add(new SessionResponse(
                    familyId,
                    reader.GetString(1),
                    reader.GetString(2),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(3)),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(4)),
                    FormatInstant(reader.GetFieldValue<DateTimeOffset>(5)),
                    reader.GetString(6),
                    reader.GetString(7),
                    caller.SessionId == familyId));
            }
            return list.ToArray();
        }, ct);

        return Results.Ok(sessions);
    }

    private static async Task<IResult> EndSessionAsync(HttpContext ctx, Guid familyId, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        await using var tx = await db.BeginWriteAsync(string.Empty, caller.UserId, ct);
        var cmd = tx.Sql("update public.refresh_token set revoked_at = now() where user_id = $1 and family_id = $2 and revoked_at is null");
        var affected = await cmd.ExecuteAsync([caller.UserId, familyId], ct);
        await tx.CommitAsync(ct);
        if (affected == 0)
            throw ProblemException.NotFound();
        return Results.NoContent();
    }
}
