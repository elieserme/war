using Decisao.Api.Common.Json;
using Decisao.Api.Features.Users.Shared;

namespace Decisao.Api.Features.Users.Members;

public sealed record MemberUser(Guid Id, string Name, string Email, bool MfaEnabled, bool SocialLoginEnabled,
    IReadOnlyList<string> SocialProviders);

/// <summary>A member of the company: the user, its roles, the stores it may operate (none is all) and its status</summary>
public sealed record MemberResponse(
    Guid Id,
    MemberUser? User,
    IReadOnlyList<RoleRef> Roles,
    IReadOnlyList<Guid> StoreIds,
    string Status,
    bool IsOwner,
    string? JobTitle,
    [property: Scale(4)] decimal CommissionPercent,
    Guid? DefaultStoreId,
    DateTime JoinedAt);
