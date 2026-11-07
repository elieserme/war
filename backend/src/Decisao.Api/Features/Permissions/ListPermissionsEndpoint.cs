using Decisao.Api.Common.Security;
using Decisao.Api.Features.Auth.Shared;
using FastEndpoints;

namespace Decisao.Api.Features.Permissions;

/// <summary>GET /v1/permissions: the catalog by module, for the role editor</summary>
public sealed class ListPermissionsEndpoint(Authenticator authenticator) : EndpointWithoutRequest<List<PermissionModule>>
{
    private static readonly List<PermissionModule> Modules = Catalog.Permissions
        .OrderBy(p => p.Module, StringComparer.Ordinal).ThenBy(p => p.Code, StringComparer.Ordinal)
        .GroupBy(p => p.Module)
        .Select(g => new PermissionModule(g.Key, g.Select(p => new PermissionItem(p.Code, p.Description)).ToList()))
        .ToList();

    public override void Configure()
    {
        Get("/v1/permissions");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        (await authenticator.Caller()).Require("roles.read");
        await Send.OkAsync(Modules, ct);
    }
}
