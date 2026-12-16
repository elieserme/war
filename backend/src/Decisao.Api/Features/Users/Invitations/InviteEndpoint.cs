using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Users.Shared;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Invitations;

/// <summary>POST /v1/users/invitations: invites an e-mail to the company; only an owner invites an owner</summary>
public sealed class InviteEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AppSettings settings)
    : Endpoint<InviteRequest, InvitationResponse>
{
    public override void Configure()
    {
        Post("/v1/users/invitations");
    }

    public override async Task HandleAsync(InviteRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Require("users.invite");
        var email = RuleExtensions.NormalizeEmail(request.Email!);
        var tenant = caller.Company();
        Invitation invitation;
        await using (var write = await writes.Begin(tenant, caller.UserId, ct))
        {
            var roles = await Memberships.Roles(db, request.RoleIds!, "roleIds", ct);
            if (roles.Any(r => r.Code == Access.OwnerRole) && !caller.Access.Owner)
            {
                throw Problem.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.").ToException();
            }
            await Memberships.RequireRoleSubset(db, caller, roles, ct);
            var stores = await Memberships.Stores(db, request.StoreIds ?? [], "storeIds", ct);
            if (await db.Sql.Scalar<bool>($"select exists (select 1 from user_company c join custom_user u on u.id = c.user_id where c.company_id = {tenant} and u.email = {email})", ct))
            {
                throw Problem.Conflict("duplicate", "Este e-mail já faz parte da empresa.").ToException();
            }
            var now = Clock.Now();
            if (await db.Sql.Exists<Invitation>($"t.company_id = {tenant} and t.email = {email} and t.status = 'pending' and t.expires_at > {now}", ct))
            {
                throw Problem.Conflict("duplicate", "Já existe um convite pendente para este e-mail.").ToException();
            }
            // A pending one that expired gives way to the new one (unique pending per e-mail)
            await db.Sql.Execute($"update invitation set status = 'expired' where company_id = {tenant} and email = {email} and status = 'pending'", ct);
            invitation = new Invitation
            {
                Id = Ids.New(), CompanyId = tenant, Email = email, Name = request.Name, RoleIds = roles.Select(r => r.Id).ToList(),
                StoreIds = stores, CreatedAt = now, CreatedBy = caller.UserId,
            };
            await InvitationMail.Send(db, settings, invitation, ct);
            await db.Sql.Insert(invitation, ct);
            // The invitation counts as a user once it has its expiry
            await Billing.Subscriptions.CheckUsers(db, tenant, ct);
            await write.Commit(ct);
        }
        await Send.ResponseAsync(InvitationResponse.Of(invitation), 201, ct);
    }
}
