using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Core;

/// <summary>
/// Gives every request an id (02 §3): the client's X-Request-Id when it is a safe token,
/// otherwise a new UUID, answered in the X-Request-Id header and in every problem+json.
/// Then turns every failure into application/problem+json (02 §8.2).
/// </summary>
public sealed partial class ProblemMiddleware(RequestDelegate next, ILogger<ProblemMiddleware> log)
{
    public const string Header = "X-Request-Id";
    private const string Type = "https://decisao.net/errors/";

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex Safe();

    public async Task InvokeAsync(HttpContext context)
    {
        var id = context.Request.Headers[Header].ToString();
        if (!Safe().IsMatch(id))
        {
            id = Guid.NewGuid().ToString();
        }
        context.Items[Header] = id;
        context.Response.Headers[Header] = id;
        try
        {
            await next(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            await Handle(context, exception);
        }
    }

    private async Task Handle(HttpContext context, Exception exception)
    {
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case Problem problem:
                    await Write(context, problem);
                    return;
                case ConflictWithoutBody:
                    Reset(context, 409);
                    return;
                case PostgresException { SqlState: var state } when state.StartsWith("23"):
                    Reset(context, 409);
                    return;
                case BadHttpRequestException { StatusCode: 413 }:
                    await Write(context, new Problem(413, "payload_too_large", "Requisição muito grande",
                        "O corpo da requisição excede o limite."));
                    return;
                case BadHttpRequestException bad:
                    await Write(context, Problem.BadRequest(bad.Message));
                    return;
                case NpgsqlException npgsql when npgsql.Message.Contains("pool", StringComparison.OrdinalIgnoreCase)
                        || cause is TimeoutException:
                    await Write(context, new Problem(503, "service_unavailable", "Serviço indisponível",
                        "A API está ocupada; tente de novo em instantes."));
                    return;
                case OperationCanceledException when context.RequestAborted.IsCancellationRequested:
                    return;
            }
        }
        log.LogError(exception, "Unexpected failure of request {RequestId}", RequestId(context));
        await Write(context, new Problem(500, "internal_error", "Erro interno",
            "Erro inesperado. Informe o requestId ao suporte."));
    }

    private static void Reset(HttpContext context, int status)
    {
        context.Response.Clear();
        context.Response.Headers[Header] = RequestId(context);
        context.Response.StatusCode = status;
    }

    public static string? RequestId(HttpContext context) => context.Items[Header] as string;

    public static async Task Write(HttpContext context, Problem problem)
    {
        Reset(context, problem.Status);
        if (problem.Status == 503)
        {
            context.Response.Headers.RetryAfter = "1";
        }
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(Body(context, problem), Wire));
    }

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>application/problem+json (02 §8.2); public for the OpenAPI document</summary>
    public sealed record ProblemBody(string Type, string Title, int Status, string Code, string Detail,
        IReadOnlyDictionary<string, List<string>>? Errors, string? RequestId);

    private static ProblemBody Body(HttpContext context, Problem problem) => new(Type + problem.Code, problem.Title,
        problem.Status, problem.Code, problem.Message, problem.Errors, RequestId(context));

    /// <summary>The failures of the routing, without a body: no route (404), wrong method (405)</summary>
    public static async Task StatusPages(StatusCodeContext status)
    {
        var context = status.HttpContext;
        var problem = context.Response.StatusCode switch
        {
            404 => Problem.NotFound(),
            405 => new Problem(405, "method_not_allowed", "Método não permitido", "Método não permitido nesta rota."),
            406 => new Problem(406, "not_acceptable", "Formato não aceito", "A API responde em application/json."),
            413 => new Problem(413, "payload_too_large", "Requisição muito grande", "O corpo da requisição excede o limite."),
            415 => new Problem(415, "unsupported_media_type", "Tipo de conteúdo não suportado",
                "Tipo de conteúdo não suportado nesta rota."),
            401 => Problem.Unauthorized("unauthorized", "Autenticação necessária."),
            _ => null,
        };
        if (problem is not null)
        {
            await Write(context, problem);
        }
    }
}

/// <summary>
/// Paginated list responses: X-Total-Count with the number of matching rows, and Link with
/// the first, last, previous and next pages (same rels as PanacheEntityResource).
/// </summary>
public static class Pages
{
    public static (int Page, int Size) Of(HttpRequest request)
    {
        var page = Int(request, "page", 0);
        var size = Int(request, "size", 20);
        if (page < 0 || size < 1)
        {
            throw Problem.BadRequest("page ou size inválido.");
        }
        return (page, size);
    }

    private static int Int(HttpRequest request, string name, int fallback)
    {
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return fallback;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw Problem.BadRequest("page ou size inválido.");
    }

    public static IResult Response<T>(HttpContext context, IEnumerable<T> items, int page, int size, long total)
    {
        var lastPage = (int)Math.Max(0, (total - 1) / size);
        var links = new List<string>
        {
            Link(context, 0, size, "first"),
            Link(context, lastPage, size, "last"),
        };
        if (page > 0)
        {
            links.Add(Link(context, Math.Min(page - 1, lastPage), size, "previous"));
        }
        if (page < lastPage)
        {
            links.Add(Link(context, page + 1, size, "next"));
        }
        context.Response.Headers.Append("Link", string.Join(", ", links));
        context.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
        return Http.Json(items.ToList());
    }

    private static string Link(HttpContext context, int page, int size, string rel)
    {
        var request = context.Request;
        var query = new StringBuilder();
        foreach (var (key, values) in request.Query)
        {
            if (key is "page" or "size")
            {
                continue;
            }
            foreach (var value in values)
            {
                query.Append(query.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=')
                    .Append(Uri.EscapeDataString(value ?? ""));
            }
        }
        query.Append(query.Length == 0 ? '?' : '&').Append("page=").Append(page).Append("&size=").Append(size);
        return $"<{request.Scheme}://{request.Host}{request.PathBase}{request.Path}{query}>; rel=\"{rel}\"";
    }
}

public static class Http
{
    /// <summary>A JSON answer with the conventions of the API</summary>
    public static IResult Json(object? value, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), Core.Json.Api),
            "application/json", Encoding.UTF8, status);

    public static IResult Created(HttpContext context, object? value, string? location = null)
    {
        context.Response.Headers.Location = location
            ?? $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{context.Request.Path}";
        return Json(value, 201);
    }

    public static IResult NoContent() => Results.NoContent();
}

/// <summary>
/// The base of every endpoint: the services of the request, the caller, the body read and
/// checked as the Java API does (400 JSON inválido, then 422 validation_error), the path
/// and query parameters (400 when they do not parse).
/// </summary>
public abstract class ApiEndpoint
{
    public HttpContext Http { get; private set; } = null!;
    public AppDb Db { get; private set; } = null!;
    public Current Current { get; private set; } = null!;
    public Settings Settings { get; private set; } = null!;

    public virtual void Bind(HttpContext context)
    {
        Http = context;
        Db = context.RequestServices.GetRequiredService<AppDb>();
        Current = context.RequestServices.GetRequiredService<Current>();
        Settings = context.RequestServices.GetRequiredService<Settings>();
    }

    protected TService Service<TService>() where TService : notnull => Http.RequestServices.GetRequiredService<TService>();

    protected Task Require(string permission) => Current.Require(permission);

    protected Task<bool> Can(string permission) => Current.Can(permission);

    protected Guid UserId => Current.UserId;

    protected string CompanyId => Current.CompanyId ?? throw Problem.Unauthorized("unauthorized", "Autenticação necessária.");

    // A path parameter that is not a UUID is a bad request
    public Guid PathId(string name = "id")
    {
        var text = Http.Request.RouteValues[name] as string;
        return Guid.TryParse(text, out var id) ? id : throw Problem.BadRequest("Parâmetro inválido no caminho.");
    }

    public string? Query(string name)
    {
        var values = Http.Request.Query[name];
        return values.Count == 0 ? null : values[0];
    }

    public Guid? QueryGuid(string name)
    {
        var text = Query(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return Guid.TryParse(text, out var id) ? id : throw Problem.BadRequest($"Valor inválido no filtro '{name}'.");
    }

    public DateOnly? QueryDate(string name)
    {
        var text = Query(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw Problem.BadRequest($"Valor inválido no filtro '{name}'.");
    }

    public bool QueryBool(string name) => string.Equals(Query(name), "true", StringComparison.OrdinalIgnoreCase);

    public int QueryInt(string name, int fallback)
    {
        var text = Query(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw Problem.BadRequest($"Valor inválido no filtro '{name}'.");
    }

    /// <summary>
    /// The JSON body: 415 for another type, 400 when it does not parse, 422 when a rule of
    /// its fields fails (or when it is missing and required, named as the Java parameter)
    /// </summary>
    public async Task<T?> Body<T>(bool required = true, string name = "request") where T : class
    {
        var request = Http.Request;
        string text;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8))
        {
            text = await reader.ReadToEndAsync(Http.RequestAborted);
        }
        if (text.Length > 0 && request.ContentType is { } type
                && !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)
                && !type.Contains("+json", StringComparison.OrdinalIgnoreCase))
        {
            throw new Problem(415, "unsupported_media_type", "Tipo de conteúdo não suportado",
                "Tipo de conteúdo não suportado nesta rota.");
        }
        T? value = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                value = JsonSerializer.Deserialize<T>(text, Core.Json.Api);
            }
            catch (JsonException e)
            {
                throw Problem.BadRequest("JSON inválido: " + JsonMessage(e));
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or OverflowException)
            {
                throw Problem.BadRequest("JSON inválido: " + e.Message);
            }
        }
        if (value is null)
        {
            if (required)
            {
                throw Problem.Validation(name, "não deve ser nulo");
            }
            return null;
        }
        Validator.Check(value);
        return value;
    }

    public async Task<T> Required<T>(string name = "request") where T : class => (await Body<T>(true, name))!;

    private static string JsonMessage(JsonException e)
    {
        var message = e.Message;
        var cut = message.IndexOf(" Path: ", StringComparison.Ordinal);
        return cut > 0 && e.InnerException is null && !message.StartsWith("Cannot deserialize") ? message[..cut] : message;
    }

    /// <summary>The file field of a multipart form, 422 without it</summary>
    public async Task<IFormFile> FileField(string name = "file")
    {
        if (!Http.Request.HasFormContentType)
        {
            throw new Problem(415, "unsupported_media_type", "Tipo de conteúdo não suportado",
                "Tipo de conteúdo não suportado nesta rota.");
        }
        var form = await Http.Request.ReadFormAsync(Http.RequestAborted);
        return form.Files.GetFile(name) ?? throw Problem.Validation(name, "Envie a imagem no campo file.");
    }

    public async Task<string?> FormValue(string name)
    {
        var form = await Http.Request.ReadFormAsync(Http.RequestAborted);
        return form.TryGetValue(name, out var value) ? value.ToString() : null;
    }

    /// <summary>Runs work in a transaction, committed when it ends without a failure</summary>
    public async Task<T> InTransaction<T>(Func<Task<T>> work)
    {
        if (Db.Database.CurrentTransaction is not null)
        {
            return await work();
        }
        await using var transaction = await Db.Database.BeginTransactionAsync(Http.RequestAborted);
        var result = await work();
        await Db.SaveChangesAsync();
        await transaction.CommitAsync();
        return result;
    }

    public async Task InTransaction(Func<Task> work) => await InTransaction(async () =>
    {
        await work();
        return true;
    });
}

public static class Endpoints
{
    /// <summary>A route whose handler is a new endpoint of type TEndpoint, per request</summary>
    public static RouteHandlerBuilder On<TEndpoint>(this IEndpointRouteBuilder routes, string method, string pattern,
        Func<TEndpoint, Task<IResult>> action, bool anonymous = false) where TEndpoint : ApiEndpoint, new()
    {
        var route = routes.MapMethods(pattern, [method], async (HttpContext context) =>
        {
            var endpoint = new TEndpoint();
            endpoint.Bind(context);
            if (!anonymous)
            {
                endpoint.Current.RequireAuthenticated();
            }
            return await action(endpoint);
        });
        // The answers every route may give (OpenAPI); the route adds its body and success (ApiDocs)
        route.Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status400BadRequest, "application/problem+json")
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status500InternalServerError, "application/problem+json");
        if (anonymous)
        {
            route.WithMetadata(new ApiDocs.Anonymous());
        }
        else
        {
            route.Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status401Unauthorized, "application/problem+json")
                .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status403Forbidden, "application/problem+json");
        }
        return route;
    }

    /// <summary>
    /// The body limit of every request (02 §3): a declared Content-Length above it is refused
    /// before reading, and a chunked body stops at the limit (Kestrel); both answer 413
    /// payload_too_large through the ProblemMiddleware
    /// </summary>
    public static IApplicationBuilder UseBodyLimit(this IApplicationBuilder app, long bytes) =>
        app.Use((context, next) =>
        {
            if (context.Request.ContentLength > bytes)
            {
                throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            }
            context.Limit(bytes);
            return next(context);
        });

    public static void Limit(this HttpContext context, long bytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
        {
            feature.MaxRequestBodySize = bytes;
        }
    }
}
