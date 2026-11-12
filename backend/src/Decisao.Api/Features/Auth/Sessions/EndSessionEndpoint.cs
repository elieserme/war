using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Sessions;

/// <summary>DELETE /v1/auth/sessions/{familyId}: ends a live session of the user (404 for another one)</summary>
public sealed class EndSessionEndpoint(AppDbContext db, Writes writes, Authenticator authenticator) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/auth/sessions/{familyId}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var family = Ids.FromPath(Route<string>("familyId", isRequired: false));
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            if (!await db.RefreshTokens.AnyAsync(t => t.UserId == caller.UserId && t.FamilyId == family && t.RevokedAt == null, ct))
            {
                throw Problem.NotFound().ToException();
            }
            await RefreshTokens.RevokeFamily(db, family, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
