using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Invitations;

public static class PendingInvitations
{
    /// <summary>The pending invitation of a token: 404 for an unknown, used or expired one</summary>
    public static async Task<Invitation> Of(AppDbContext db, string? token, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(token ?? "");
        var now = Clock.Now();
        return await db.Invitations.AsNoTracking()
            .FirstOrDefaultAsync(i => i.TokenHash == hash && i.Status == "pending" && i.ExpiresAt > now, ct)
            ?? throw Problem.NotFound().ToException();
    }
}
