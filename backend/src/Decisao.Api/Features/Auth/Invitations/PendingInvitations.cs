using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Auth.Invitations;

public static class PendingInvitations
{
    /// <summary>The pending invitation of a token: 404 for an unknown, used or expired one</summary>
    public static async Task<Invitation> Of(AppDbContext db, string? token, CancellationToken ct)
    {
        var hash = OpaqueTokens.Hash(token ?? "");
        var now = Clock.Now();
        return await db.Sql.First<Invitation>($"t.token_hash = {hash} and t.status = 'pending' and t.expires_at > {now}", ct: ct)
            ?? throw Problem.NotFound().ToException();
    }
}
