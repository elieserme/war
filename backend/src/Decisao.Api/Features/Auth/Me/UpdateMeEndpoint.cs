using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Me;

/// <summary>PUT /v1/auth/me: the name, phone and locale of the user</summary>
public sealed class UpdateMeEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, Profiles profiles)
    : Endpoint<UpdateMeRequest, MeResponse>
{
    public override void Configure()
    {
        Put("/v1/auth/me");
        AllowAnonymous();
    }

    public override async Task HandleAsync(UpdateMeRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        await using (var write = await writes.BeginGlobal(caller.UserId, ct))
        {
            var user = await db.CustomUsers.FirstAsync(u => u.Id == caller.UserId, ct);
            user.Name = request.Name!;
            user.Phone = request.Phone;
            user.Locale = request.Locale ?? user.Locale;
            user.UpdatedAt = Common.Clock.Now();
            await write.Commit(ct);
        }
        await Send.OkAsync(await profiles.Of(caller, ct), ct);
    }
}
