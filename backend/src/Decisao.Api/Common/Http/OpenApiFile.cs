namespace Decisao.Api.Common.Http;

/// <summary>
/// GET /openapi/v1.json: the OpenAPI document of the endpoints, a file of the build
/// (Common/Http/openapi.json, embedded), compressed once at the first request. The tests write
/// it from the endpoints with FastEndpoints.Swagger (OpenApiTests, OPENAPI_WRITE=1) and fail
/// when it is not the one the endpoints make: NSwag, all reflection, stays out of the API
/// (Native AOT), and the document is not generated at each start.
/// </summary>
public static class OpenApiFile
{
    public const string Resource = "Decisao.Api.Common.Http.openapi.json";

    private static readonly Lazy<Precompressed> Served = new(() =>
    {
        using var stream = typeof(OpenApiFile).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException("openapi.json is not embedded");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return new Precompressed("application/json", bytes.ToArray());
    });

    public static Task Serve(HttpContext context) => Served.Value.Result(context).ExecuteAsync(context);
}
