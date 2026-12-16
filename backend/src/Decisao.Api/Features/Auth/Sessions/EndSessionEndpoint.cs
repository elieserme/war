using Decisao.Api.Domain.Entities;
using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Auth.Sessions;

/// <summary>DELETE /v1/auth/sessions/{familyId}: ends a live session of the user (404 for another one)</summary>
public sealed class EndSessionEndpoint(AppDbContext db, Writes writes, Authenticator authenticator) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/auth/sessions/{familyId}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var family = Ids.FromPath(Route<string>("familyId", isRequired: false));
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            if (!await db.Sql.Exists<RefreshToken>($"t.user_id = {caller.UserId} and t.family_id = {family} and t.revoked_at is null", ct))
            {
                throw Problem.NotFound().ToException();
            }
            await RefreshTokens.RevokeFamily(db, family, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
