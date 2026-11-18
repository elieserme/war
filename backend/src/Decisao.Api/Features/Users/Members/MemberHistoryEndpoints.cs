using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Members;

// A membership is never deleted: someone leaves the company by being blocked (status
// suspended, UpdateMemberEndpoint), which ends their sessions in it and keeps who did what in
// the history. There is no DELETE, trash nor restore of users, and no users.delete permission.

/// <summary>GET /v1/users/{id}/revisions</summary>
public sealed class MemberRevisionsEndpoint(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<List<RevisionResponse>>
{
    public override void Configure()
    {
        Get("/v1/users/{id}/revisions");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        await this.Caller("users.audit");
        var list = await Crud.Revisions(db, data => data,
            db.AuditRecords.Where(r => r.EntityType == Memberships.Entity && r.EntityId == id).OrderBy(r => r.RevisionId), ct);
        if (list.Count == 0)
        {
            throw Problem.NotFound().ToException();
        }
        await Send.OkAsync(list, ct);
    }
}
