using Decisao.Api.Common.Crud;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Users.Invitations;

/// <summary>GET /v1/users/invitations: the invitations of the company, newest first</summary>
public sealed class ListInvitationsEndpoint(AppDbContext db) : EndpointWithoutRequest<List<InvitationResponse>>
{
    public override void Configure()
    {
        Get("/v1/users/invitations");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("users.read");
        var company = caller.CompanyId;
        var rows = await db.Sql.List<Domain.Entities.Invitation>($"t.company_id = {company}", "t.created_at desc, t.id desc", ct);
        await Send.OkAsync(rows.Select(InvitationResponse.Of).ToList(), ct);
    }
}
