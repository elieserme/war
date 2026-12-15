using Decisao.Api.Common.Problems;

namespace Decisao.Api.Common.Security;

/// <summary>The authenticated user of a request, with the company of the token and its access there</summary>
public sealed class Caller(TokenClaims claims, Access access)
{
    public Guid UserId => claims.UserId;
    public string Email => claims.Email;
    public string CompanyId => claims.CompanyId;
    public Guid? MembershipId => claims.MembershipId;
    public Guid? SessionId => claims.SessionId;
    public Access Access { get; } = access;

    /// <summary>The company of the token: 401 for a token without one</summary>
    public string Company() => CompanyId.Length > 0
        ? CompanyId
        : throw Problem.Unauthorized("unauthorized", "Autenticação necessária.").ToException();

    /// <summary>403 membership_inactive for a suspended access, 403 forbidden without the permission</summary>
    public void Require(string permission)
    {
        if (!Access.Active)
        {
            throw Problem.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.").ToException();
        }
        if (!Access.Permissions.Contains(permission))
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: " + permission).ToException();
        }
    }

    /// <summary>The stores a member is restricted to; null for the owner and for a member of every store</summary>
    public IReadOnlyList<Guid>? StoreScope() => Access.Owner || Access.StoreIds.Count == 0 ? null : Access.StoreIds;

    public bool AllowedStore(Guid store) => StoreScope() is not { } scope || scope.Contains(store);

    /// <summary>403 store_forbidden for a store outside the ones of the membership</summary>
    public void RequireStore(Guid store)
    {
        if (!AllowedStore(store))
        {
            throw Problems.Problem.Forbidden("store_forbidden", "Você não tem acesso a esta loja.").ToException();
        }
    }

    public bool Can(string permission) => Access.Active && Access.Permissions.Contains(permission);
}
