using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Security;

/// <summary>
/// The caller of the request, from the Bearer token (docs/02-api.md §5.1): 401 without a
/// valid token. A token with a company loads the access of the membership (cached) and sets
/// the tenant of the request, so the queries of the endpoint see only that company.
/// </summary>
public sealed class Authenticator(IHttpContextAccessor http, JwtTokens tokens, AccessCache accesses, TenantContext tenant)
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
            if (access.ReadOnly && Writes(http.HttpContext!.Request))
            {
                throw SubscriptionReadOnly().ToException();
            }
        }
        tenant.Set(claims.CompanyId, claims.UserId);
        return caller = new Caller(claims, access);
    }

    /// <summary>
    /// A request that changes data of the company: any method but GET, HEAD and OPTIONS, outside
    /// /v1/auth (the session and the profile of the user), /v1/billing (to pay) and /v1/support
    /// (an unpaid company may still ask for help)
    /// </summary>
    private static bool Writes(HttpRequest request)
    {
        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method))
        {
            return false;
        }
        var path = request.Path.Value ?? "";
        return !path.StartsWith("/v1/auth/", StringComparison.Ordinal) && !path.StartsWith("/v1/billing/", StringComparison.Ordinal)
            && !path.StartsWith("/v1/support/", StringComparison.Ordinal);
    }

    /// <summary>402 subscription_read_only: the company sees, exports and pays, but does not write</summary>
    public static Problem SubscriptionReadOnly() => new(402, "subscription_read_only", "Assinatura pendente",
        "A empresa está somente leitura até o pagamento da assinatura. O proprietário regulariza em Configurações > Assinatura.");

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
