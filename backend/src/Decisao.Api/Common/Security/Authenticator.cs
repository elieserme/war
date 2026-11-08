using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Common.Security;

/// <summary>
/// The caller of the request, from the Bearer token (docs/02-api.md §5.1): 401 without a
/// valid token. A token with a company loads the access of the membership (cached) and sets
/// the tenant of the request, so the queries of the endpoint see only that company. With
/// a company, the connection of the request is opened then and kept to its end, so its
/// session gets the tenant once (TenantSession) and not at every query.
/// </summary>
public sealed class Authenticator(IHttpContextAccessor http, JwtTokens tokens, AccessCache accesses, TenantContext tenant,
    AppDbContext db)
{
    private Caller? caller;

    public async Task<Caller> Caller()
    {
        if (caller is not null)
        {
            return caller;
        }
        var token = Bearer();
        if (token.Length == 0)
        {
            throw Problem.Unauthorized("unauthorized", "Autenticação necessária.").ToException();
        }
        var (claims, code) = await tokens.Validate(token);
        if (claims is null)
        {
            throw Problem.Unauthorized(code, "Token de acesso inválido ou expirado.").ToException();
        }
        var access = Access.None;
        if (claims.CompanyId.Length > 0 && claims.MembershipId is { } membership)
        {
            if (!Cnpj.IsValidTenant(claims.CompanyId))
            {
                throw Problem.Unauthorized("token_invalid", "Token de acesso inválido ou expirado.").ToException();
            }
            access = await accesses.Load(claims.CompanyId, membership);
        }
        tenant.Set(claims.CompanyId, claims.UserId);
        if (claims.CompanyId.Length > 0)
        {
            // Closed when the context goes back to the pool, at the end of the request
            await db.Database.OpenConnectionAsync(http.HttpContext?.RequestAborted ?? default);
        }
        return caller = new Caller(claims, access);
    }

    /// <summary>The caller of a route where the token is optional: none without a valid one</summary>
    public async Task<Caller?> MaybeCaller()
    {
        if (Bearer().Length == 0)
        {
            return null;
        }
        try
        {
            return await Caller();
        }
        catch (ProblemException e) when (e.Problem.Status == 401)
        {
            return null;
        }
    }

    private string Bearer()
    {
        var header = http.HttpContext?.Request.Headers.Authorization.ToString() ?? "";
        return header.Length >= 7 && header[..7].Equals("bearer ", StringComparison.OrdinalIgnoreCase)
            ? header[7..].Trim()
            : "";
    }
}
