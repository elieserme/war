using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Logging;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Infrastructure.Http;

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

        // 1. Request ID + Security Headers + Timing + Problem+JSON error handling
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
            context.Response.Headers["X-Request-Id"] = requestId;

            // Baseline HTTP security headers (matching api/internal/server/server.go)
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (hasTls)
                context.Response.Headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";

            var path = context.Request.Path.Value ?? string.Empty;
            if (path.StartsWith("/v1/auth/", StringComparison.Ordinal) ||
                path.StartsWith("/v1/platform/auth/", StringComparison.Ordinal))
            {
                context.Response.Headers["Cache-Control"] = "no-store";
            }

            try
            {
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
                var problem = badReq.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? ProblemException.TooLarge()
                    : ProblemException.BadRequest(badReq.Message);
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

    private static Task WriteProblemAsync(HttpContext context, ProblemException problem, string requestId)
    {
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
