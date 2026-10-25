using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Decisao.Api.Core;

/// <summary>
/// The OpenAPI document (/openapi/v1.json, read by Scalar at /docs). Every route is a handler
/// of HttpContext (Endpoints.On), so the generator learns the bodies and the answers only from
/// the metadata of the route (Accepts, Produces); this adds what is common to all of them:
/// - the schemas as the API writes them (Json.Api: camelCase, decimals as strings, hidden fields out);
/// - the bearer token, required by every route that is not anonymous;
/// - page, size and sort on the paginated lists (ListOf), with X-Total-Count and Link.
/// </summary>
public static class ApiDocs
{
    /// <summary>Marks a route answering a page of a list (Pages.Response)</summary>
    public sealed class Paged;

    /// <summary>The query parameters a route reads itself (Query("document")), all optional text</summary>
    public sealed record QueryParameters(string[] Names);

    /// <summary>Marks a route that needs no token (Endpoints.On with anonymous)</summary>
    public sealed class Anonymous;

    private const string Bearer = "Bearer";

    public static void Configure(OpenApiOptions options)
    {
        // RevisionOf<Brand> -> RevisionOfBrand (the default doubles the "Of")
        options.CreateSchemaReferenceId = info => info.Type.IsGenericType && !IsCollection(info.Type)
            ? info.Type.Name[..info.Type.Name.IndexOf('`')] + string.Concat(info.Type.GetGenericArguments().Select(a => a.Name))
            : OpenApiOptions.CreateDefaultSchemaReferenceId(info);

        // The converters of Json.Api write strings; the generator sees only a converter
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
            var nullable = context.JsonTypeInfo.Type != type ? JsonSchemaType.Null : 0;
            (JsonSchemaType Type, string Format, string? Pattern)? wire =
                type == typeof(decimal) ? (JsonSchemaType.String, "decimal", @"^-?\d+(\.\d+)?$")   // "12.50"
                : type == typeof(Guid) ? (JsonSchemaType.String, "uuid", null)
                : type == typeof(DateTimeOffset) ? (JsonSchemaType.String, "date-time", null)          // Instant, UTC
                : null;
            if (wire is { } w)
            {
                schema.Type = w.Type | nullable;
                schema.Format = w.Format;
                schema.Pattern = w.Pattern;
            }
            return Task.CompletedTask;
        });

        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info.Title = "Decisão API";
            // The origin of the page (/docs): the generator takes the host and scheme of the request,
            // which behind the TLS proxy are http and internal, and the browser refuses them
            document.Servers = [new OpenApiServer { Url = "/" }];
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
            document.Components.SecuritySchemes[Bearer] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "O accessToken de /v1/auth/signin, /v1/auth/signup ou /v1/auth/refresh.",
            };
            return Task.CompletedTask;
        });

        options.AddOperationTransformer((operation, context, _) =>
        {
            var metadata = context.Description.ActionDescriptor.EndpointMetadata;
            // The handlers read the path parameters from HttpContext, so the generator does not list them
            foreach (var name in PathParameters(context.Description.RelativePath))
            {
                operation.Parameters ??= [];
                if (!operation.Parameters.Any(p => p.Name == name && p.In == ParameterLocation.Path))
                {
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = name,
                        In = ParameterLocation.Path,
                        Required = true,
                        Schema = name.EndsWith("id", StringComparison.OrdinalIgnoreCase)
                            ? new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
                            : new OpenApiSchema { Type = JsonSchemaType.String },
                    });
                }
            }
            if (!metadata.OfType<Anonymous>().Any() && context.Description.RelativePath?.StartsWith("v1/") == true)
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(Bearer, context.Document)] = [],
                });
            }
            foreach (var name in metadata.OfType<QueryParameters>().SelectMany(q => q.Names))
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(Query(name, null!, JsonSchemaType.String, null));
            }
            if (metadata.OfType<Paged>().Any())
            {
                operation.Parameters ??= [];
                operation.Parameters.Add(Query("page", "Página, a partir de 0.", JsonSchemaType.Integer, "0"));
                operation.Parameters.Add(Query("size", "Itens por página.", JsonSchemaType.Integer, "20"));
                operation.Parameters.Add(Query("sort",
                    "Campos separados por vírgula; '-' antes do campo para ordem decrescente (sort=name,-createdAt).",
                    JsonSchemaType.String, null));
                if (operation.Responses?.TryGetValue("200", out var ok) == true && ok is OpenApiResponse response)
                {
                    response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                    response.Headers["X-Total-Count"] = new OpenApiHeader
                    {
                        Description = "Total de itens, em todas as páginas.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
                    };
                    response.Headers["Link"] = new OpenApiHeader
                    {
                        Description = "Links das páginas first, last, previous e next (RFC 8288).",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String },
                    };
                }
            }
            return Task.CompletedTask;
        });
    }

    private static IEnumerable<string> PathParameters(string? path) =>
        System.Text.RegularExpressions.Regex.Matches(path ?? "", @"\{([^}:?]+)[^}]*\}").Select(m => m.Groups[1].Value);

    private static bool IsCollection(Type type) =>
        type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static OpenApiParameter Query(string name, string? description, JsonSchemaType type, string? example) => new()
    {
        Name = name,
        In = ParameterLocation.Query,
        Description = description,
        Required = false,
        Schema = new OpenApiSchema { Type = type },
        Example = example is null ? null : System.Text.Json.Nodes.JsonValue.Create(example),
    };

    /// <summary>A route answering a page of a list of T (Pages.Response)</summary>
    public static RouteHandlerBuilder ProducesPage<T>(this RouteHandlerBuilder route) =>
        route.Produces<List<T>>().WithMetadata(new Paged());

    /// <summary>The multipart body of an upload: one file in the field "file"</summary>
    public sealed record FileUpload(IFormFile File);

    /// <summary>A route reading an uploaded file (multipart/form-data, field "file")</summary>
    public static RouteHandlerBuilder AcceptsFile(this RouteHandlerBuilder route) =>
        route.Accepts<FileUpload>("multipart/form-data")
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status413PayloadTooLarge, "application/problem+json")
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status415UnsupportedMediaType, "application/problem+json");

    /// <summary>404 problem+json: the record of the path does not exist in the company</summary>
    public static RouteHandlerBuilder ProducesNotFound(this RouteHandlerBuilder route) =>
        route.Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status404NotFound, "application/problem+json");

    /// <summary>409 problem+json: a rule of the record refuses it (status, last owner, ...)</summary>
    public static RouteHandlerBuilder ProducesConflict(this RouteHandlerBuilder route) =>
        route.Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status409Conflict, "application/problem+json");

    /// <summary>An action on a record of the path (Resource.Transition): the record after it, 404 or 409</summary>
    public static RouteHandlerBuilder ProducesTransition<T>(this RouteHandlerBuilder route) =>
        route.Produces<T>().ProducesNotFound().ProducesConflict();

    /// <summary>Query parameters the handler reads from HttpContext (Query, QueryGuid, QueryDate)</summary>
    public static RouteHandlerBuilder WithQuery(this RouteHandlerBuilder route, params string[] names) =>
        route.WithMetadata(new QueryParameters(names));

    /// <summary>A route reading a JSON body of T</summary>
    public static RouteHandlerBuilder AcceptsJson<T>(this RouteHandlerBuilder route) where T : notnull =>
        route.Accepts<T>("application/json");
}
