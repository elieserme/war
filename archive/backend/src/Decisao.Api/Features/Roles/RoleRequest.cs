using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Roles;

/// <summary>The body of POST and PUT /v1/roles (isSystem is set only by the seed)</summary>
[BodyName("entity")]
public sealed class RoleRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? Description { get; init; }
    public List<string>? PermissionCodes { get; init; }
}
