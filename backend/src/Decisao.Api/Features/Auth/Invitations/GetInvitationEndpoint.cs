using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Invitations;

/// <summary>GET /v1/auth/invitations/{token}: what the page of the invitation shows, without a token</summary>
public sealed class GetInvitationEndpoint(AppDbContext db) : EndpointWithoutRequest<InvitationResponse>
{
    public override void Configure()
    {
        Get("/v1/auth/invitations/{token}");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var invitation = await PendingInvitations.Of(db, Route<string>("token", isRequired: false), ct);
        var company = await db.Companies.AsNoTracking().Where(c => c.Id == invitation.CompanyId).Select(c => c.TradeName)
            .FirstOrDefaultAsync(ct) ?? throw Problem.NotFound().ToException();
        var hasAccount = await db.CustomUsers.AnyAsync(u => u.Email == invitation.Email, ct);
        await Send.OkAsync(new InvitationResponse(company, invitation.Email, hasAccount, invitation.ExpiresAt), ct);
    }
}
