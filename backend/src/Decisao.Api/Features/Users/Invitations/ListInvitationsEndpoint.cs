using Decisao.Api.Common.Crud;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Users.Invitations;

/// <summary>GET /v1/users/invitations: the invitations of the company, newest first</summary>
public sealed class ListInvitationsEndpoint(AppDbContext db) : EndpointWithoutRequest<List<InvitationResponse>>
{
    public override void Configure()
    {
        Get("/v1/users/invitations");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("users.read");
        var company = caller.CompanyId;
        var rows = await db.Invitations.AsNoTracking().Where(i => i.CompanyId == company)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).ToListAsync(ct);
        await Send.OkAsync(rows.Select(InvitationResponse.Of).ToList(), ct);
    }
}
