using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Members;

/// <summary>DELETE /v1/users/{id}: the member leaves the company (to the trash); never the last active owner</summary>
public sealed class RemoveMemberEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AuditTrail trail,
    AccessCache accesses) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/users/{id}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.delete");
        await using (var write = await writes.Begin(caller.Company(), caller.UserId, ct))
        {
            var member = await Memberships.Find(db, id, true, ct) ?? throw Problem.NotFound().ToException();
            if (member.ActiveOwner)
            {
                await Memberships.RequireOtherOwner(db, ct);
            }
            await Memberships.Remove(db, trail, member, ct);
            await write.Commit(ct);
        }
        accesses.Invalidate();
        await Send.NoContentAsync(ct);
    }
}
