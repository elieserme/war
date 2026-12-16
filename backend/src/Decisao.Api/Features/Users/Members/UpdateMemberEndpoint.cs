using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Members;

/// <summary>
/// PUT /v1/users/{id}: only an owner gives or takes the owner role; the last active owner
/// keeps it and stays active; a member no longer active loses its sessions in the company
/// </summary>
public sealed class UpdateMemberEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AuditTrail trail,
    AccessCache accesses) : Endpoint<UpdateMemberRequest, MemberResponse>
{
    public override void Configure()
    {
        Put("/v1/users/{id}");
    }

    public override async Task HandleAsync(UpdateMemberRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.update");
        var tenant = caller.Company();
        await using (var write = await writes.Begin(tenant, caller.UserId, ct))
        {
            var member = await Memberships.Find(db, id, true, ct) ?? throw Problem.NotFound().ToException();
            var before = member.Snapshot();
            var roles = await Memberships.Roles(db, request.RoleIds ?? [], "roleIds", ct);
            var ownerAfter = roles.Any(r => r.Code == Access.OwnerRole);
            if (!caller.Access.Owner && member.HasRole(Access.OwnerRole))
            {
                throw Problem.Forbidden("forbidden", "Só um proprietário pode alterar um proprietário.").ToException();
            }
            if (member.HasRole(Access.OwnerRole) != ownerAfter && !caller.Access.Owner)
            {
                throw Problem.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.").ToException();
            }
            await Memberships.RequireRoleSubset(db, caller, roles, ct);
            var stores = await Memberships.Stores(db, request.StoreIds ?? [], "storeIds", ct);
            if (request.DefaultStoreId is { } store && (await Memberships.ExistingStores(db, [store], ct)).Count == 0)
            {
                throw Problem.InvalidReference("defaultStoreId").ToException();
            }
            var status = request.Status ?? member.Row.Status;
            if (member.ActiveOwner && !(ownerAfter && status == "active"))
            {
                await Memberships.RequireOtherOwner(db, ct);
            }
            var row = member.Row;
            var wasActive = row.Status == "active";
            row.Status = status;
            row.JobTitle = request.JobTitle;
            row.DefaultStoreId = request.DefaultStoreId;
            row.CommissionPercent = Math.Round(request.CommissionPercent ?? 0m, 4, MidpointRounding.ToEven);
            await Memberships.Update(db, trail, before, member with { Roles = roles, Stores = stores });
            if (status != "active")
            {
                await Memberships.RevokeUserInCompany(db, row.UserId, ct);
            }
            else if (!wasActive)
            {
                // Active again: one more user of the plan
                await Billing.Subscriptions.CheckUsers(db, caller.Company(), ct);
            }
            await write.Commit(ct);
        }
        accesses.Invalidate();
        await Send.OkAsync(await MemberViews.One(db, id, ct), ct);
    }
}
