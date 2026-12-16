using Decisao.Api.Domain.Entities;
using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.Sessions;

/// <summary>GET /v1/auth/sessions: the live refresh tokens of the user, the newest first</summary>
public sealed class ListSessionsEndpoint(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<SessionResponse>>
{
    public override void Configure()
    {
        Get("/v1/auth/sessions");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var now = Clock.Now();
        var rows = await db.Sql.Rows($"""
            select t.family_id, t.company_id, (select c.trade_name from company c where c.id = t.company_id),
                   (select min(s.created_at) from refresh_token s where s.user_id = t.user_id and s.family_id = t.family_id),
                   t.created_at, t.expires_at, t.user_agent, t.ip
            from refresh_token t where t.user_id = {caller.UserId} and t.revoked_at is null and t.expires_at > {now}
            order by t.created_at desc
            """, r => new SessionResponse(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDateTime(3),
                r.GetDateTime(4), r.GetDateTime(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                caller.SessionId == r.GetGuid(0)), ct);
        await Send.OkAsync(rows, ct);
    }
}
