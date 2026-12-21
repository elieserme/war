namespace Decisao.Api.Features.Roles;

public sealed record RoleResponse(Guid Id, string Code, string Name, string? Description, bool IsSystem,
    IReadOnlyList<string> PermissionCodes);
