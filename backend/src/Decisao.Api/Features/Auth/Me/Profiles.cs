using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Me;

/// <summary>The answer of /v1/auth/me, from the caller and its access</summary>
public sealed class Profiles(AppDbContext db, TokenIssuer issuer)
{
    public async Task<MeResponse> Of(Caller caller, CancellationToken ct)
    {
        var company = caller.Company();
        if (caller.MembershipId is null)
        {
            throw Problem.Unauthorized("token_invalid", "Token de acesso inválido ou expirado.").ToException();
        }
        var user = await db.CustomUsers.AsNoTracking().FirstAsync(u => u.Id == caller.UserId, ct);
        var row = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == company, ct) ?? throw AuthProblems.Inactive();
        var access = caller.Access;
        return new MeResponse(issuer.View(user), issuer.View(row), access.Roles, access.VisiblePermissions(), access.StoreIds,
            await TokenIssuer.ActiveCompanies(db, user.Id, ct));
    }
}
