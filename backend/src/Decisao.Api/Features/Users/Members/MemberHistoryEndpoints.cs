using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Members;

/// <summary>GET /v1/users/trash: the members removed, newest first</summary>
public sealed class MemberTrashEndpoint(AppDbContext db) : EndpointWithoutRequest<List<RevisionResponse>>
{
    public override void Configure()
    {
        Get("/v1/users/trash");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("users.delete");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var deleted = Crud.Deleted(db, Memberships.Entity);
        var total = await deleted.LongCountAsync(ct);
        var list = await Crud.Revisions(db, data => data,
            deleted.OrderByDescending(r => r.RevisionId).Skip(page * size).Take(size), ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list.OrderByDescending(r => r.Revision).ToList(), ct);
    }
}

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

/// <summary>
/// POST /v1/users/{id}/restore: the member back, with the roles and stores of the snapshot
/// that still exist; 409 when the user is a member again
/// </summary>
public sealed class RestoreMemberEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AuditTrail trail,
    AccessCache accesses) : Endpoint<RecordPath, MemberResponse>
{
    public override void Configure()
    {
        Post("/v1/users/{id}/restore");
        AllowAnonymous();
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.delete");
        await using (var write = await writes.Begin(caller.Company(), caller.UserId, ct))
        {
            if (await db.Memberships.AnyAsync(m => m.Id == id, ct))
            {
                throw Problem.Conflict("conflict", "O registro já existe.").ToException();
            }
            var data = await Crud.Deleted(db, Memberships.Entity).Where(r => r.EntityId == id).Select(r => r.Data)
                .FirstOrDefaultAsync(ct) ?? throw Problem.NotFound().ToException();
            var member = Memberships.FromSnapshot(JsonNode.Parse(data)!) ?? throw Problem.NotFound().ToException();
            if (await db.Memberships.AnyAsync(m => m.UserId == member.Row.UserId, ct))
            {
                throw Problem.Conflict("restore_conflict", "O usuário já faz parte da empresa.").ToException();
            }
            var roles = await Memberships.ExistingRoles(db, member.Roles.Select(r => r.Id), ct);
            var stores = await Memberships.ExistingStores(db, member.Stores, ct);
            if (member.Row.DefaultStoreId is { } store && !stores.Contains(store)
                && (await Memberships.ExistingStores(db, [store], ct)).Count == 0)
            {
                member.Row.DefaultStoreId = null;
            }
            Memberships.Insert(db, trail, member with { Roles = roles, Stores = stores });
            await write.Commit(ct);
        }
        accesses.Invalidate();
        await Send.OkAsync(await MemberViews.One(db, id, ct), ct);
    }
}
