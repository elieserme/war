using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Logging;
using Decisao.Core.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Http.Features;

namespace Decisao.Core.Api.Infrastructure.Http;

public sealed class LimitedBodyStream(Stream inner, long limit) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _read; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
        Count(await inner.ReadAsync(buffer, ct));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    private int Count(int n)
    {
        _read += n;
        if (_read > limit)
            throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
        return n;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public static partial class HttpPipelineExtensions
{
    public const string RequestIdItemKey = "RequestId";

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex SafeRequestIdRegex();

    public static string GetRequestId(this HttpContext context)
    {
        if (context.Items.TryGetValue(RequestIdItemKey, out var value) && value is string id && id.Length > 0)
            return id;

        id = Guid.NewGuid().ToString();
        context.Items[RequestIdItemKey] = id;
        context.Response.Headers["X-Request-Id"] = id;
        return id;
    }

    public static void UseCoreApiMiddlewares(this WebApplication app, bool hasTls)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Core.Http");
        var settings = app.Services.GetRequiredService<AppSettings>();

        Func<object, Task> writeHeaders = state =>
        {
            var context = (HttpContext)state;
            var path = context.Request.Path.Value ?? string.Empty;
            var headers = context.Response.Headers;
            headers["X-Request-Id"] = context.GetRequestId();
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (hasTls)
                headers["Strict-Transport-Security"] = "max-age=31536000";
            if (path.StartsWith("/v1/auth/", StringComparison.Ordinal) ||
                path.StartsWith("/v1/platform/auth/", StringComparison.Ordinal))
            {
                headers["Cache-Control"] = "no-store";
            }
            return Task.CompletedTask;
        };

        // 1. Request ID + Security Headers + BodyLimit + Timing + Problem+JSON error handling
        app.Use(async (context, next) =>
        {
            var debugLog = logger.IsEnabled(LogLevel.Debug);
            var start = debugLog ? Stopwatch.GetTimestamp() : 0L;
            var incomingId = context.Request.Headers.TryGetValue("X-Request-Id", out var idVals) && idVals.Count > 0
                ? idVals[0]
                : null;
            var requestId = !string.IsNullOrEmpty(incomingId) && SafeRequestIdRegex().IsMatch(incomingId)
                ? incomingId
                : Guid.NewGuid().ToString();

            context.Items[RequestIdItemKey] = requestId;

            var path = context.Request.Path.Value ?? string.Empty;
            context.Response.OnStarting(writeHeaders, context);

            try
            {
                var maxBody = settings.MaxBodyBytes;
                if (context.Request.ContentLength > maxBody)
                    throw ProblemException.TooLarge();
                if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false })
                    context.Request.Body = new LimitedBodyStream(context.Request.Body, maxBody);

                await next(context);

                if (!context.Response.HasStarted &&
                    context.Response.StatusCode >= 400 &&
                    context.Response.ContentLength is null or 0 &&
                    string.IsNullOrEmpty(context.Response.ContentType))
                {
                    var mapped = ProblemException.FromStatusCode(context.Response.StatusCode);
                    if (mapped is not null)
                        await WriteProblemAsync(context, mapped, requestId);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                if (!context.Response.HasStarted)
                    context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
            catch (DbConflictException)
            {
                if (!context.Response.HasStarted)
                    context.Response.StatusCode = StatusCodes.Status409Conflict;
            }
            catch (ProblemException problem)
            {
                if (problem.Status >= 500)
                    ApiLog.ServerProblem(logger, problem.Status, problem.Code, context.Request.Method, path, requestId, problem.Detail);

                if (!context.Response.HasStarted)
                    await WriteProblemAsync(context, problem, requestId);
            }
            catch (BadHttpRequestException badReq)
            {
                var problem = badReq.StatusCode switch
                {
                    StatusCodes.Status413PayloadTooLarge => ProblemException.TooLarge(),
                    StatusCodes.Status415UnsupportedMediaType => ProblemException.UnsupportedMediaType(),
                    _ => ProblemException.BadRequest(badReq.Message)
                };
                if (!context.Response.HasStarted)
                    await WriteProblemAsync(context, problem, requestId);
            }
            catch (JsonException jsonEx)
            {
                if (!context.Response.HasStarted)
                    await WriteProblemAsync(context, ProblemException.BadRequest($"JSON inválido: {jsonEx.Message}"), requestId);
            }
            catch (Exception ex)
            {
                ApiLog.UnhandledException(logger, ex, context.Request.Method, path, requestId);
                if (!context.Response.HasStarted)
                    await WriteProblemAsync(context, ProblemException.Internal(), requestId);
            }
            finally
            {
                if (debugLog)
                {
                    var elapsedMs = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    ApiLog.RequestCompleted(logger, context.Request.Method, path, context.Response.StatusCode, elapsedMs, requestId);
                }
            }
        });
    }

    private static readonly Lazy<string> NotFoundHtmlTemplate = new(() =>
    {
        using var stream = typeof(HttpPipelineExtensions).Assembly.GetManifestResourceStream("Decisao.Core.Api.Infrastructure.Http.NotFound.html");
        if (stream is null) return "<!doctype html><html><body><h1>Página não encontrada</h1><code>{{RequestId}}</code></body></html>";
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });

    private static bool WantsHtmlNotFound(HttpContext context)
    {
        var method = context.Request.Method;
        if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
            return false;
        var accept = context.Request.Headers.Accept.ToString();
        return accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    private static Task WriteHtmlNotFoundAsync(HttpContext context, string requestId)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers["Cache-Control"] = "no-store";
        if (HttpMethods.IsHead(context.Request.Method))
            return Task.CompletedTask;
        var pathEncoded = WebUtility.HtmlEncode(context.Request.Path.Value ?? "/");
        var idEncoded = WebUtility.HtmlEncode(requestId);
        var html = NotFoundHtmlTemplate.Value
            .Replace("{{Path}}", pathEncoded, StringComparison.Ordinal)
            .Replace("{{RequestId}}", idEncoded, StringComparison.Ordinal);
        return context.Response.WriteAsync(html, Encoding.UTF8, context.RequestAborted);
    }

    private static Task WriteProblemAsync(HttpContext context, ProblemException problem, string requestId)
    {
        if (problem.Status == StatusCodes.Status404NotFound && WantsHtmlNotFound(context))
            return WriteHtmlNotFoundAsync(context, requestId);

        context.Response.StatusCode = problem.Status;
        context.Response.ContentType = "application/problem+json";
        if (problem.Status == StatusCodes.Status503ServiceUnavailable)
            context.Response.Headers["Retry-After"] = "1";

        var payload = problem.ToResponse(requestId);
        return JsonSerializer.SerializeAsync(
            context.Response.Body,
            payload,
            AppJsonContext.Default.ApiProblemResponse,
            context.RequestAborted);
    }
}
