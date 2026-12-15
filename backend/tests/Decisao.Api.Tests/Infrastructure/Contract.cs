using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisao.Api.Tests.Infrastructure;

/// <summary>
/// The answers of the tests against the contract, the OpenAPI document of the Go API
/// (Contract/openapi.json), as api/internal/testcontract does there: every JSON answer has each
/// property its schema requires (null only where the schema allows it), no property the schema
/// does not declare, and the declared types and enums. What this API already broke when the
/// check came is in Contract/known.txt, which only shrinks; anything else fails the run.
/// CONTRACT_ISSUES=file writes what a run broke.
/// </summary>
public static class Contract
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Contract");
    private static readonly JsonObject Schemas;
    private static readonly List<(string[] Segments, JsonObject Operations)> Paths = [];
    // A broken rule → the first answer that broke it
    private static readonly ConcurrentDictionary<string, string> Broken = new();

    static Contract()
    {
        var document = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "openapi.json")))!;
        Schemas = document["components"]!["schemas"]!.AsObject();
        foreach (var (path, operations) in document["paths"]!.AsObject())
        {
            Paths.Add((path.Trim('/').Split('/'), operations!.AsObject()));
        }
        // The static segments first, as the router matches them (/v1/products/lookup before /{id})
        Paths.Sort((a, b) =>
        {
            for (var i = 0; i < a.Segments.Length && i < b.Segments.Length; i++)
            {
                var (pa, pb) = (a.Segments[i].StartsWith('{'), b.Segments[i].StartsWith('{'));
                if (pa != pb)
                {
                    return pa ? 1 : -1;
                }
            }
            return a.Segments.Length.CompareTo(b.Segments.Length);
        });
    }

    /// <summary>
    /// Records what the answer to method path breaks. Answers that are not JSON (files, CSV,
    /// PDF, HTML) and those of routes outside the document are not checked.
    /// </summary>
    public static void Check(string method, string path, int status, string contentType, byte[] body)
    {
        if (body.Length == 0 || !contentType.Contains("json"))
        {
            return;
        }
        path = path.Split('?', '#')[0];
        var segments = path.Trim('/').Split('/');
        var match = Paths.FirstOrDefault(t => t.Segments.Length == segments.Length
            && t.Segments.Zip(segments).All(p => p.First.StartsWith('{') || p.First == p.Second));
        if (match.Operations?[method.ToLowerInvariant()] is not JsonObject operation)
        {
            return;
        }
        var template = "/" + string.Join('/', match.Segments);
        var where = $"{method} {path} → {status}";
        var responses = operation["responses"] as JsonObject;
        if ((responses?[status.ToString()] ?? responses?["default"]) is not JsonObject response)
        {
            Issue($"{method} {template}: answers {status}, not in the document", where);
            return;
        }
        if (response["content"]?[contentType.Split(';')[0].Trim()]?["schema"] is not JsonObject schema)
        {
            return;
        }
        JsonNode? value;
        try
        {
            value = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            Issue($"{method} {template} {status}: not JSON", where);
            return;
        }
        Check(value, schema, $"{method} {template} {status}", where);
    }

    private static void Issue(string rule, string where) => Broken.TryAdd(rule, where);

    // Walks value against schema; at names the place in the document (a schema and its property,
    // or the operation for an inline schema)
    private static void Check(JsonNode? value, JsonObject schema, string at, string where)
    {
        if ((string?)schema["$ref"] is { } reference)
        {
            var name = reference.Replace("#/components/schemas/", "");
            if (Schemas[name] is JsonObject target)
            {
                Check(value, target, name, where);
            }
            else
            {
                Issue($"{at}: $ref {reference} not found", where);
            }
            return;
        }
        var types = TypesOf(schema);
        bool Declared(params string[] names) => types.Count == 0 || names.Any(types.Contains);
        var declared = string.Join('|', types.Order());
        if (value is null)
        {
            if (!Declared("null"))
            {
                Issue($"{at}: null, not declared nullable", where);
            }
            return;
        }
        if (schema["enum"] is JsonArray values && !values.Any(e => Text(e) == Text(value)))
        {
            Issue($"{at}: {Text(value)} not in the enum", where);
        }
        switch (value)
        {
            case JsonObject map:
                if (!Declared("object"))
                {
                    Issue($"{at}: an object, declared {declared}", where);
                    return;
                }
                var properties = schema["properties"] as JsonObject;
                var extra = schema["additionalProperties"];
                foreach (var name in schema["required"] as JsonArray ?? [])
                {
                    if (!map.ContainsKey((string)name!))
                    {
                        Issue($"{at}.{name}: required, absent from the answer", where);
                    }
                }
                foreach (var (name, item) in map)
                {
                    if (properties?[name] is JsonObject property)
                    {
                        Check(item, property, $"{at}.{name}", where);
                    }
                    else if (extra is JsonObject any)
                    {
                        Check(item, any, $"{at}[*]", where);
                    }
                    else if (properties is not null && !(extra is JsonValue open && open.GetValueKind() == JsonValueKind.True))
                    {
                        Issue($"{at}.{name}: answered, not in the schema", where);
                    }
                }
                break;
            case JsonArray list:
                if (!Declared("array"))
                {
                    Issue($"{at}: an array, declared {declared}", where);
                    return;
                }
                if (schema["items"] is JsonObject items)
                {
                    foreach (var item in list)
                    {
                        Check(item, items, $"{at}[]", where);
                    }
                }
                break;
            default:
                var kind = value.GetValueKind() switch
                {
                    JsonValueKind.String => "string",
                    JsonValueKind.Number => "number",
                    _ => "boolean",
                };
                if (!Declared(kind) && !(kind == "number" && types.Contains("integer")))
                {
                    Issue($"{at}: a {kind}, declared {declared}", where);
                }
                break;
        }
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? (string)value! : node?.ToJsonString() ?? "null";

    private static HashSet<string> TypesOf(JsonObject schema)
    {
        var types = schema["type"] switch
        {
            JsonArray many => many.Select(t => (string)t!).ToHashSet(),
            JsonValue one => [(string)one!],
            _ => new HashSet<string>(),
        };
        if (schema["nullable"] is JsonValue nullable && nullable.GetValueKind() == JsonValueKind.True)
        {
            types.Add("null");
        }
        return types;
    }

    /// <summary>The rules the answers broke, sorted; with the first answer that broke each</summary>
    public static IReadOnlyList<(string Rule, string Where)> Issues() =>
        Broken.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => (i.Key, i.Value)).ToList();

    /// <summary>
    /// At the end of a run: fails it when the answers broke a rule Contract/known.txt does not list
    /// </summary>
    public static void Report()
    {
        var issues = Issues();
        if (Environment.GetEnvironmentVariable("CONTRACT_ISSUES") is { Length: > 0 } file)
        {
            File.WriteAllLines(file, issues.Select(i => i.Rule));
        }
        var known = File.ReadAllLines(Path.Combine(Folder, "known.txt")).ToHashSet();
        var fresh = issues.Where(i => !known.Contains(i.Rule)).ToList();
        if (fresh.Count > 0)
        {
            var message = $"The answers broke the contract of the Go API ({fresh.Count}):\n"
                + string.Join('\n', fresh.Select(i => $"  {i.Rule}   ({i.Where})"));
            // xUnit names a failure of the cleanup without its message: the list goes to the console too
            Console.Error.WriteLine("\n" + message);
            throw new Xunit.Sdk.XunitException(message);
        }
    }
}
