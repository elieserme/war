using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.SignOut;

/// <summary>POST /v1/auth/signout: ends the session (of the access token, or of the refresh token sent), or all of them</summary>
public sealed class SignOutEndpoint(AppDbContext db, Writes writes, Authenticator authenticator) : Endpoint<SignOutRequest>
{
    public override void Configure()
    {
        Post("/v1/auth/signout");
        AllowAnonymous();
    }

    public override async Task HandleAsync(SignOutRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            if (request.AllDevices == true)
            {
                await RefreshTokens.RevokeUser(db, caller.UserId, null, ct);
            }
            else
            {
                var family = caller.SessionId;
                if (request.RefreshToken is { } refresh)
                {
                    var hash = OpaqueTokens.Hash(refresh);
                    var found = await db.RefreshTokens.Where(t => t.TokenHash == hash)
                        .Select(t => new { t.UserId, t.FamilyId }).FirstOrDefaultAsync(ct);
                    if (found is not null && found.UserId == caller.UserId)
                    {
                        family = found.FamilyId;
                    }
                }
                if (family is { } f)
                {
                    await RefreshTokens.RevokeFamily(db, f, ct);
                }
            }
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
