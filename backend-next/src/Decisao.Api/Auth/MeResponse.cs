using Decisao.Api.Features.Auth.Shared;

namespace Decisao.Api.Features.Auth.Me;

/// <summary>The user, the company of the token and what the user may do there</summary>
public sealed record MeResponse(UserView User, CompanyView Company, IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions, IReadOnlyList<Guid> Stores, IReadOnlyList<CompanyChoice> Companies);
