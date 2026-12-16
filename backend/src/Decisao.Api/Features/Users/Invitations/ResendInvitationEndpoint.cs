using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Invitations;

/// <summary>POST /v1/users/invitations/{id}/resend: a new link (pending or expired invitations only)</summary>
public sealed class ResendInvitationEndpoint(AppDbContext db, Writes writes, Authenticator authenticator, AppSettings settings)
    : Endpoint<RecordPath, InvitationResponse>
{
    public override void Configure()
    {
        Post("/v1/users/invitations/{id}/resend");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.invite");
        Domain.Entities.Invitation invitation;
        await using (var write = await writes.Begin(caller.Company(), caller.UserId, ct))
        {
            invitation = await InvitationMail.Find(db, id, ct);
            var expired = InvitationResponse.StatusOf(invitation) == "expired";
            switch (InvitationResponse.StatusOf(invitation))
            {
                case "pending" or "expired":
                    break;
                case "accepted":
                    throw Problem.Conflict("conflict", "Este convite já foi aceito.").ToException();
                default:
                    throw Problem.Conflict("conflict", "Este convite já foi revogado.").ToException();
            }
            await InvitationMail.Send(db, settings, invitation, ct);
            await db.Sql.Update(invitation, ct);
            // An expired invitation pending again counts once more
            if (expired)
            {
                await Billing.Subscriptions.CheckUsers(db, caller.Company(), ct);
            }
            await write.Commit(ct);
        }
        await Send.OkAsync(InvitationResponse.Of(invitation), ct);
    }
}

/// <summary>DELETE /v1/users/invitations/{id}: the link stops working (not for an accepted one)</summary>
public sealed class RevokeInvitationEndpoint(AppDbContext db, Writes writes, Authenticator authenticator) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/users/invitations/{id}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var id = Ids.FromPath(Route<string>("id", isRequired: false));
        caller.Require("users.invite");
        await using (var write = await writes.Begin(caller.Company(), caller.UserId, ct))
        {
            var invitation = await InvitationMail.Find(db, id, ct);
            if (invitation.Status == "accepted")
            {
                throw Problem.Conflict("conflict", "Este convite já foi aceito.").ToException();
            }
            invitation.Status = "revoked";
            await db.Sql.Update(invitation, ct);
            await write.Commit(ct);
        }
        await Send.NoContentAsync(ct);
    }
}
