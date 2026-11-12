using Decisao.Api.Common;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Sessions;

/// <summary>GET /v1/auth/sessions: the live refresh tokens of the user, the newest first</summary>
public sealed class ListSessionsEndpoint(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<SessionResponse>>
{
    public override void Configure()
    {
        Get("/v1/auth/sessions");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var now = Clock.Now();
        var rows = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == caller.UserId && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.FamilyId, t.CompanyId,
                TradeName = db.Companies.Where(c => c.Id == t.CompanyId).Select(c => c.TradeName).FirstOrDefault(),
                StartedAt = db.RefreshTokens.Where(s => s.UserId == t.UserId && s.FamilyId == t.FamilyId).Min(s => s.CreatedAt),
                t.CreatedAt, t.ExpiresAt, t.UserAgent, t.Ip,
            })
            .ToListAsync(ct);
        await Send.OkAsync(rows.Select(r => new SessionResponse(r.FamilyId, r.CompanyId, r.TradeName, r.StartedAt, r.CreatedAt,
            r.ExpiresAt, r.UserAgent, r.Ip, caller.SessionId == r.FamilyId)).ToList(), ct);
    }
}
