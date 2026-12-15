using Decisao.Api.Common.Problems;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Common.Http;

/// <summary>
/// Turns every failure into the answers of the Go API (docs/02-api.md §8.2): the problems of
/// the code, 409 without a body for a constraint of the database (SQLSTATE 23*), 503 for a
/// pool that gave no connection in time, 413 above the body limit, and 500 for anything else
/// (logged with the request id, the cause never answered)
/// </summary>
public sealed class ErrorHandling(RequestDelegate next, ILogger<ErrorHandling> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception error) when (!context.Response.HasStarted)
        {
            await Answer(context, error);
        }
    }

    private Task Answer(HttpContext context, Exception error)
    {
        switch (Classify(error))
        {
            case ProblemException p:
                if (p.Problem.Status >= 500)
                {
                    logger.LogWarning("{Detail} requestId={RequestId} method={Method} path={Path} status={Status}",
                        p.Problem.Detail, RequestIds.Of(context), context.Request.Method, context.Request.Path, p.Problem.Status);
                }
                return ProblemWriter.WriteAsync(context, p.Problem);
            case ConflictException:
                return ProblemWriter.WriteConflictAsync(context);
            default:
                logger.LogError(error, "unexpected failure requestId={RequestId} method={Method} path={Path}",
                    RequestIds.Of(context), context.Request.Method, context.Request.Path);
                return ProblemWriter.WriteAsync(context, Problem.Internal());
        }
    }

    /// <summary>What a failure is to the client: a problem, a conflict, or internal (itself)</summary>
    public static Exception Classify(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case ProblemException or ConflictException:
                    return e;
                case PostgresException pg when pg.SqlState.StartsWith("23", StringComparison.Ordinal):
                    return new ConflictException();
                case BadHttpRequestException bad when bad.StatusCode == 413:
                    return Problem.TooLarge().ToException();
                case BadHttpRequestException bad:
                    return Problem.BadRequest(bad.Message).ToException();
                case NpgsqlException npg when npg.Message.Contains("The connection pool has been exhausted", StringComparison.Ordinal):
                    return Problem.Unavailable().ToException();
                case TimeoutException:
                    return Problem.Unavailable().ToException();
                case OperationCanceledException when e is not TaskCanceledException { InnerException: TimeoutException }:
                    return e;
            }
        }
        return error is DbUpdateException { InnerException: PostgresException pg2 } && pg2.SqlState.StartsWith("23", StringComparison.Ordinal)
            ? new ConflictException()
            : error;
    }
}

/// <summary>
/// The answers of the routing without a body (404, 405, 406, 413, 415) as problems; the 404
/// asked by a browser (GET or HEAD with Accept text/html) is the page of NotFound.html
/// </summary>
public static class StatusAnswers
{
    private static readonly string Page = LoadPage();

    private static string LoadPage()
    {
        using var stream = typeof(StatusAnswers).Assembly.GetManifestResourceStream("Decisao.Api.Common.Http.NotFound.html")
            ?? throw new InvalidOperationException("NotFound.html is not embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static IApplicationBuilder UseStatusAnswers(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        await next(context);
        var response = context.Response;
        if (response.HasStarted || response.ContentLength > 0 || !string.IsNullOrEmpty(response.ContentType))
        {
            return;
        }
        // An answer without a body from an endpoint of the API is its own; the others (no
        // route, a method or a content type the route does not take) come from the routing
        var routed = context.GetEndpoint()?.Metadata.GetMetadata<FastEndpoints.EndpointDefinition>() is not null;
        if (response.StatusCode == 404 && !routed && WantsPage(context.Request))
        {
            await WritePage(context);
            return;
        }
        if (response.StatusCode is 404 or 405 or 406 or 413 or 415 && !routed
            && Problem.OfStatus(response.StatusCode) is { } problem)
        {
            await ProblemWriter.WriteAsync(context, problem);
        }
    });

    private static bool WantsPage(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal);

    private static async Task WritePage(HttpContext context)
    {
        var html = Page
            .Replace("{{Path}}", System.Net.WebUtility.HtmlEncode(context.Request.Path.Value ?? "/"), StringComparison.Ordinal)
            .Replace("{{RequestId}}", System.Net.WebUtility.HtmlEncode(RequestIds.Of(context)), StringComparison.Ordinal);
        var response = context.Response;
        response.StatusCode = 404;
        response.ContentType = "text/html; charset=UTF-8";
        response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await response.WriteAsync(html);
        }
    }
}
