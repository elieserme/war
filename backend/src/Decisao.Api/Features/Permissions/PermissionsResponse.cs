namespace Decisao.Api.Features.Permissions;

public sealed record PermissionItem(string Code, string Description);

/// <summary>The permissions of a module of the catalog</summary>
public sealed record PermissionModule(string Module, IReadOnlyList<PermissionItem> Permissions);
