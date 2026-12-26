namespace Decisao.Core.Api.Features.Sync;

public static partial class SyncEndpoints
{
    public static void MapSyncEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/sync").WithTags("Sync");

        group.MapGet("/changes", GetChangesAsync)
            .WithSummary("Fetch incremental entity changes since a cursor");

        group.MapGet("/events", StreamEventsAsync)
            .WithSummary("Subscribe to real-time tenant sync events via Server-Sent Events (SSE)");

        group.MapGet("/devices", ListDevicesAsync)
            .WithSummary("List registered sync devices");

        group.MapGet("/devices/{id}", GetDeviceAsync)
            .WithSummary("Get a registered sync device by id");

        group.MapPut("/devices/{id}", PutDeviceAsync)
            .WithSummary("Register or update a sync device by id");

        group.MapDelete("/devices/{id}", RevokeDeviceAsync)
            .WithSummary("Revoke a registered sync device");
    }
}
