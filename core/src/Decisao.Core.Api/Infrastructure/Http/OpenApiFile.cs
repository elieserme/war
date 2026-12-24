using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.OpenApi;

namespace Decisao.Core.Api.Infrastructure.Http;

public sealed partial class OpenApiFile(IServiceProvider services) : IHostedLifecycleService
{
    public const string Resource = "Decisao.Core.Api.Infrastructure.Http.openapi.json";

    private readonly TaskCompletionSource<PrecompressedDocument> _document = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task StartingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken ct) => Task.CompletedTask;

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    public async Task StartedAsync(CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredKeyedService<IOpenApiDocumentProvider>("v1");
        var generated = await provider.GetOpenApiDocumentAsync(ct);
        using var stream = typeof(OpenApiFile).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"Embedded resource '{Resource}' not found.");
        var contract = JsonNode.Parse(stream)!.AsObject();
        var paths = contract["paths"]!.AsObject();

        // Os metadados versionados preservam os esquemas de IResult, permissões e erros de domínio.
        var definitions = paths.ToDictionary(p => Parameter().Replace(p.Key, "{}").TrimEnd('/'));
        var operations = new JsonObject();
        foreach (var (route, path) in generated.Paths)
        {
            if (path.Operations is null) continue;
            var key = Parameter().Replace(route, "{}").TrimEnd('/');
            if (!definitions.TryGetValue(key, out var definition))
                throw new InvalidOperationException($"Missing OpenAPI contract for {route}");
            var item = operations[definition.Key] as JsonObject ?? new JsonObject();
            foreach (var (method, operation) in path.Operations)
            {
                var verb = method.Method.ToLowerInvariant();
                var metadata = definition.Value![verb]?.DeepClone()
                    ?? throw new InvalidOperationException($"Missing OpenAPI contract for {method} {route}");
                if (metadata["summary"] is null && operation.Summary is not null)
                    metadata["summary"] = operation.Summary;
                item[verb] = metadata;
            }
            operations[definition.Key] = item;
        }
        contract["paths"] = operations;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            contract.WriteTo(writer);
        _document.SetResult(new PrecompressedDocument(buffer.ToArray()));
    }

    public async Task Serve(HttpContext context)
    {
        var doc = await _document.Task.WaitAsync(context.RequestAborted);
        await doc.ExecuteAsync(context);
    }
}
