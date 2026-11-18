using System.Text;
using Decisao.Api.Common.Problems;
using FastEndpoints;

namespace Decisao.Api.Common.Http;

/// <summary>The name of a missing body in its 422 (the Go API says "request" or "entity")</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BodyNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>A body that may be absent: an empty body binds as {}</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OptionalBodyAttribute : Attribute;

/// <summary>A route that takes multipart (an upload): no JSON checks</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class FormBodyAttribute : Attribute;

/// <summary>
/// The body of a JSON route, before the binding of FastEndpoints, as core.ReadBody of the Go
/// API: an empty body (or null) is 422 "não deve ser nulo" under the name of the body (or {}
/// where it is optional); a body of another content type is 415
/// </summary>
public sealed class JsonBodies(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var definition = context.GetEndpoint()?.Metadata.GetMetadata<EndpointDefinition>();
        var type = definition?.ReqDtoType;
        if (type is null || type == typeof(EmptyRequest) || HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
            || HttpMethods.IsDelete(request.Method) && request.ContentLength is null or 0
            || type.IsDefined(typeof(FormBodyAttribute), false))
        {
            await next(context);
            return;
        }
        request.EnableBuffering();
        string text;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true))
        {
            text = await reader.ReadToEndAsync(context.RequestAborted);
        }
        request.Body.Position = 0;
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed == "null")
        {
            if (type.IsDefined(typeof(OptionalBodyAttribute), false))
            {
                Replace(request, "{}");
                await next(context);
                return;
            }
            var name = (Attribute.GetCustomAttribute(type, typeof(BodyNameAttribute)) as BodyNameAttribute)?.Name ?? "request";
            throw Problem.Invalid(name, "não deve ser nulo").ToException();
        }
        var kind = request.ContentType?.ToLowerInvariant() ?? "";
        if (kind.Length > 0 && !kind.StartsWith("application/json", StringComparison.Ordinal) && !kind.Contains("+json", StringComparison.Ordinal))
        {
            throw Problem.UnsupportedMediaType().ToException();
        }
        if (kind.Length == 0)
        {
            request.ContentType = "application/json";
        }
        await next(context);
    }

    private static void Replace(HttpRequest request, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        request.Body = new MemoryStream(bytes);
        request.ContentLength = bytes.Length;
        request.ContentType = "application/json";
    }
}
