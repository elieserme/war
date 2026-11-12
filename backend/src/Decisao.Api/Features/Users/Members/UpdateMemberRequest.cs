using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Users.Members;

/// <summary>PUT /v1/users/{id}: the roles, stores and status of the member (what is left out is cleared)</summary>
[BodyName("update")]
public sealed class UpdateMemberRequest
{
    public List<Guid>? RoleIds { get; init; }
    public List<Guid>? StoreIds { get; init; }
    public string? Status { get; init; }
    public string? JobTitle { get; init; }
    public decimal? CommissionPercent { get; init; }
    public Guid? DefaultStoreId { get; init; }
}
