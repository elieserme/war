using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using FastEndpoints;

namespace Decisao.Api.Features.Stores;

/// <summary>PUT /v1/stores/{id}/image (multipart, field file): the store with its photo</summary>
public sealed class PutStoreImage : EndpointWithoutRequest<StoreResponse>
{
    private static readonly StoreResource Resource = new();

    public override void Configure()
    {
        Put("/v1/stores/{recordId}/image");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Common.Security.Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        await Send.OkAsync(await this.Replace(Resource, "store", "stores", c => c.ImagePath, (c, k) => c.ImagePath = k,
            upload.File, ct), ct);
    }
}

/// <summary>DELETE /v1/stores/{id}/image (204)</summary>
public sealed class DeleteStoreImage : EndpointWithoutRequest
{
    private static readonly StoreResource Resource = new();

    public override void Configure()
    {
        Delete("/v1/stores/{recordId}/image");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Replace(Resource, "store", "stores", c => c.ImagePath, (c, k) => c.ImagePath = k, null, ct);
        await Send.NoContentAsync(ct);
    }
}
