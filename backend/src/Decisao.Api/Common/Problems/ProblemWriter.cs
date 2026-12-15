using System.Text.Encodings.Web;
using System.Text.Json;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Common.Problems;

/// <summary>
/// Writes a problem as application/problem+json, in the order of the Go API (type, title,
/// status, code, detail, errors, requestId), with the request id of the X-Request-Id header
/// </summary>
public static class ProblemWriter
{
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Body(Problem problem, string requestId)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            w.WriteStartObject();
            w.WriteString("type", Problem.TypeBase + problem.Code);
            w.WriteString("title", problem.Title);
            w.WriteNumber("status", problem.Status);
            w.WriteString("code", problem.Code);
            w.WriteString("detail", problem.Detail);
            if (problem.Errors is not null)
            {
                w.WriteStartObject("errors");
                foreach (var (field, messages) in problem.Errors.OrderBy(e => e.Key, StringComparer.Ordinal))
                {
                    w.WriteStartArray(field);
                    foreach (var m in messages)
                    {
                        w.WriteStringValue(m);
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteString("requestId", requestId);
            w.WriteEndObject();
        }
        return buffer.ToArray();
    }

    public static async Task WriteAsync(HttpContext context, Problem problem)
    {
        var response = context.Response;
        if (response.HasStarted)
        {
            return;
        }
        response.Clear();
        RequestIds.Echo(context);
        response.StatusCode = problem.Status;
        response.ContentType = "application/problem+json";
        if (problem.Status == 503)
        {
            response.Headers.RetryAfter = "1";
        }
        await response.Body.WriteAsync(Body(problem, RequestIds.Of(context)));
    }

    public static Task WriteConflictAsync(HttpContext context)
    {
        var response = context.Response;
        if (!response.HasStarted)
        {
            response.Clear();
            RequestIds.Echo(context);
            response.StatusCode = 409;
        }
        return Task.CompletedTask;
    }
}
