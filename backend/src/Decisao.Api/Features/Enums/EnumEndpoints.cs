using System.Text.Json.Nodes;
using Decisao.Api.Common.Security;
using FastEndpoints;

namespace Decisao.Api.Features.Enums;

/// <summary>GET /v1/enums: {name: [{value, label}]}, for any signed-in user</summary>
public sealed class ListEnums : EndpointWithoutRequest<JsonObject>
{
    public override void Configure()
    {
        Get("/v1/enums");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var all = new JsonObject();
        foreach (var e in EnumCatalog.All)
        {
            all[e.Name] = new JsonArray(e.Options.Select(o => (JsonNode)new JsonObject { ["value"] = o.Value, ["label"] = o.Label }).ToArray());
        }
        await Send.OkAsync(all, ct);
    }
}
