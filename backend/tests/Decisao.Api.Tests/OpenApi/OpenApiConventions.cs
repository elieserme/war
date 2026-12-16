using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;
using FastEndpoints.Swagger;
using Microsoft.Extensions.DependencyInjection;
using NJsonSchema;
using NJsonSchema.Generation.TypeMappers;
using NSwag;
using NSwag.Generation.Processors;
using NSwag.Generation.Processors.Contexts;

namespace Decisao.Api.Tests.OpenApi;

/// <summary>
/// The generation of the OpenAPI document of the API, here in the tests so that NSwag (all
/// reflection) is not in the API, which serves the file it writes (Native AOT); and the
/// touches on the generated OpenAPI document that the endpoints cannot say themselves:
/// they all authenticate in code (Authenticator), so the bearer token is the rule and the
/// public routes are listed; the errors are the Problem of the API; the uploads are forms
/// with a file; a record id is {id}, as in the contract of the Go API.
/// </summary>
public sealed class OpenApiConventions : IDocumentProcessor
{
    public const string Bearer = "Bearer";

    /// <summary>The routes without a token (as the routes are after {recordId} is {id})</summary>
    public static readonly HashSet<string> Public =
    [
        "post /v1/auth/signup", "post /v1/auth/signin", "post /v1/auth/refresh", "post /v1/auth/recover-password",
        "post /v1/auth/reset-password", "post /v1/auth/mfa/verify", "post /v1/auth/social", "post /v1/billing/mercadopago/webhook", "get /v1/auth/invitations/{token}", "post /v1/auth/invitations/{token}/accept",
        "get /v1/utils/cep/{cep}", "get /v1/utils/cnpj/{cnpj}", "get /health", "get /health/live", "get /health/ready",
    ];

    /// <summary>The uploads: multipart with the image in "file", and these other fields</summary>
    private static readonly Dictionary<string, string[]> Uploads = new()
    {
        ["put /v1/auth/me/avatar"] = [],
        ["put /v1/companies/current/logo"] = [],
        ["put /v1/products/{id}/image"] = [],
        ["post /v1/products/{id}/images"] = ["altText"],
        ["put /v1/product-categories/{id}/image"] = [],
        ["put /v1/stores/{id}/image"] = [],
        ["put /v1/service-orders/{id}/signature"] = ["kind"],
    };

    /// <summary>JSON built by hand (enums, lookups, reports) is any JSON, not the members of JsonNode</summary>
    public static void MapJsonNodes(NJsonSchema.Generation.JsonSchemaGeneratorSettings settings)
    {
        foreach (var type in new[] { typeof(JsonNode), typeof(JsonObject), typeof(JsonArray), typeof(JsonValue) })
        {
            settings.TypeMappers.Add(new PrimitiveTypeMapper(type, schema =>
            {
                if (type == typeof(JsonObject))
                {
                    schema.Type = JsonObjectType.Object;
                }
                else if (type == typeof(JsonArray))
                {
                    schema.Type = JsonObjectType.Array;
                }
            }));
        }
    }

    private static JsonSchema ProblemSchema()
    {
        var problem = new JsonSchema { Type = JsonObjectType.Object, Description = "An error of the API (RFC 9457)" };
        foreach (var (name, type) in new[]
        {
            ("type", JsonObjectType.String), ("title", JsonObjectType.String), ("status", JsonObjectType.Integer),
            ("code", JsonObjectType.String), ("detail", JsonObjectType.String), ("requestId", JsonObjectType.String),
        })
        {
            problem.Properties[name] = new JsonSchemaProperty { Type = type };
        }
        problem.Properties["errors"] = new JsonSchemaProperty
        {
            Type = JsonObjectType.Object,
            Description = "The messages of each invalid field (422)",
            AdditionalPropertiesSchema = new JsonSchema { Type = JsonObjectType.Array, Item = new JsonSchema { Type = JsonObjectType.String } },
        };
        return problem;
    }

    /// <summary>
    /// Registers the generator of the document, as the API did before it served the file:
    /// FastEndpoints.Swagger (NSwag) over the endpoints, with these conventions
    /// </summary>
    public static void Register(IServiceCollection services) =>
        services.SwaggerDocument(openApi =>
        {
            openApi.ShortSchemaNames = true;
            openApi.EnableJWTBearerAuth = false;
            openApi.AutoTagPathSegmentIndex = 2;
            // Reflection here, in the tests: the names and converters of the API, not its ApiJsonContext
            openApi.SerializerSettings = options =>
            {
                JsonConventions.Configure(options);
                options.TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
                {
                    Modifiers = { JsonConventions.ApplyScales },
                };
            };
            openApi.DocumentSettings = document =>
            {
                document.DocumentName = "v1";
                document.Title = "decisao.net API";
                document.Version = "v1";
                MapJsonNodes(document.SchemaSettings);
                document.DocumentProcessors.Add(new OpenApiConventions());
            };
        });

    /// <summary>
    /// The document of the endpoints, as the API serves it (Common/Http/openapi.json). NSwag
    /// leaves out an empty security, so the public routes get their "security": [] here; and the
    /// servers are relative ("/").
    /// </summary>
    public static async Task<string> Generate(IServiceProvider services)
    {
        var document = await services.GetRequiredService<NSwag.Generation.IOpenApiDocumentGenerator>().GenerateAsync("v1");
        document.Servers.Clear();
        document.Servers.Add(new OpenApiServer { Url = "/" });
        var json = JsonNode.Parse(document.ToJson())!;
        foreach (var (path, item) in json["paths"]!.AsObject())
        {
            foreach (var (method, operation) in item!.AsObject())
            {
                if (Public.Contains(method + " " + path))
                {
                    operation!["security"] = new JsonArray();
                }
            }
        }
        return json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public void Process(DocumentProcessorContext context)
    {
        var document = context.Document;
        var problem = ProblemSchema();
        document.Definitions.Remove("ErrorResponse");
        document.Definitions["Problem"] = problem;
        document.SecurityDefinitions.Clear();
        document.SecurityDefinitions[Bearer] = new OpenApiSecurityScheme
        {
            Type = OpenApiSecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        };
        var paths = document.Paths.ToList();
        document.Paths.Clear();
        foreach (var (route, item) in paths)
        {
            var path = route.Replace("{recordId}", "{id}", StringComparison.Ordinal);
            foreach (var (method, operation) in item)
            {
                var key = method + " " + path;
                foreach (var parameter in operation.Parameters.Where(p => p.Kind == OpenApiParameterKind.Path && p.Name == "recordId"))
                {
                    parameter.Name = "id";
                }
                operation.Security = Public.Contains(key)
                    ? []
                    : [new OpenApiSecurityRequirement { [Bearer] = [] }];
                foreach (var response in operation.Responses.Values)
                {
                    if (response.Content.Remove("application/problem+json") | response.Content.Values.Any(c => c.Schema?.Reference?.Title == "ErrorResponse"))
                    {
                        response.Content.Clear();
                        response.Content["application/problem+json"] = new OpenApiMediaType { Schema = new JsonSchema { Reference = problem } };
                    }
                }
                if (Uploads.TryGetValue(key, out var fields))
                {
                    var form = new JsonSchema { Type = JsonObjectType.Object, RequiredProperties = { "file" } };
                    form.Properties["file"] = new JsonSchemaProperty
                    {
                        Type = JsonObjectType.String, Format = "binary", Description = "A JPEG, PNG or WebP image",
                    };
                    foreach (var field in fields)
                    {
                        form.Properties[field] = new JsonSchemaProperty { Type = JsonObjectType.String };
                    }
                    operation.RequestBody = new OpenApiRequestBody
                    {
                        IsRequired = true,
                        Content = { ["multipart/form-data"] = new OpenApiMediaType { Schema = form } },
                    };
                }
            }
            document.Paths[path] = item;
        }
    }
}
