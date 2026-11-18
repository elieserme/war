using Decisao.Api.Common.Http;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Me;

/// <summary>The avatar of the user, in users/{userId}/avatar: the user is global, so the key has no company prefix</summary>
public static class Avatars
{
    public static Task Replace(AppDbContext db, Writes writes, Images images, Guid user, byte[]? data, CancellationToken ct) =>
        images.Replace($"users/{user}/avatar", data, async key =>
        {
            await using var write = await writes.BeginGlobal(user, ct);
            var row = await db.CustomUsers.FromSql($"select * from custom_user where id = {user} for update").FirstAsync(ct);
            var previous = row.AvatarPath;
            row.AvatarPath = key;
            await write.Commit(ct);
            return previous;
        }, ct);
}

/// <summary>PUT /v1/auth/me/avatar (multipart, field file): the profile with the new avatar</summary>
public sealed class PutAvatarEndpoint(AppDbContext db, Writes writes, Images images, Profiles profiles) : EndpointWithoutRequest<MeResponse>
{
    public override void Configure()
    {
        Put("/v1/auth/me/avatar");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        images.CheckSize(upload.File.Length);
        await Avatars.Replace(db, writes, images, caller.UserId, upload.File, ct);
        await Send.OkAsync(await profiles.Of(caller, ct), ct);
    }
}

/// <summary>DELETE /v1/auth/me/avatar (204)</summary>
public sealed class DeleteAvatarEndpoint(AppDbContext db, Writes writes, Images images) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/auth/me/avatar");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        await Avatars.Replace(db, writes, images, caller.UserId, null, ct);
        await Send.NoContentAsync(ct);
    }
}
