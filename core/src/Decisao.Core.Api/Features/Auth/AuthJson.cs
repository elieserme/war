using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Auth;

internal static partial class AuthParitySupport
{
    private static readonly JsonWriterOptions RelaxedWriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false
    };

    public static string SerializeJson(JsonNode node)
    {
        using var ms = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(ms, RelaxedWriterOptions))
        {
            node.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public static byte[] SerializeToUtf8Bytes(JsonNode node)
    {
        using var ms = new MemoryStream(256);
        using (var writer = new Utf8JsonWriter(ms, RelaxedWriterOptions))
        {
            node.WriteTo(writer);
        }
        return ms.ToArray();
    }

    public static IResult JsonResult(JsonNode node, int statusCode = StatusCodes.Status200OK) =>
        Results.Text(SerializeJson(node), "application/json", Encoding.UTF8, statusCode);

    public static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    public static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
            arr.Add((JsonNode)JsonValue.Create(v)!);
        return arr;
    }

    public static JsonArray ToJsonArray(IEnumerable<Guid> values)
    {
        var arr = new JsonArray();
        foreach (var v in values)
            arr.Add((JsonNode)JsonValue.Create(v.ToString())!);
        return arr;
    }

    public static Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct) =>
        ReadJsonObjectAsync(ctx, allowEmpty: true, ct);

    public static string? OptionalString(JsonObject obj, string property)
    {
        if (!obj.TryGetPropertyValue(property, out var node) || node is null)
            return null;
        if (node is JsonValue jv && jv.TryGetValue<string>(out var s))
            return s;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{property}' deve ser um texto.");
    }

    public static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, bool allowEmpty, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 &&
            !contentType.StartsWith("application/json", StringComparison.Ordinal) &&
            !contentType.Contains("+json", StringComparison.Ordinal))
        {
            throw ProblemException.UnsupportedMediaType();
        }

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (allowEmpty)
                return new JsonObject();
            throw ProblemException.Invalid("request", "não deve ser nulo");
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw ProblemException.BadRequest($"JSON inválido: {ex.Message}");
        }

        if (parsed is null)
        {
            if (allowEmpty)
                return new JsonObject();
            throw ProblemException.Invalid("request", "não deve ser nulo");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }

    public static string? GetOptionalString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
            return s;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um texto.");
    }

    public static string RequireNonBlankString(JsonObject obj, string key)
    {
        var val = GetOptionalString(obj, key);
        if (string.IsNullOrWhiteSpace(val))
            throw ProblemException.Invalid(key, "não deve estar em branco");
        return val;
    }

    public static bool? GetOptionalBool(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<bool>(out var b))
            return b;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser true ou false.");
    }

    public static long? GetOptionalInt64(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<string>(out var s) && long.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
        }
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um número inteiro.");
    }

    public static decimal? GetOptionalDecimal(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d)) return d;
            if (v.TryGetValue<string>(out var s) &&
                !string.IsNullOrWhiteSpace(s) &&
                decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um número.");
    }

    public static Guid? GetOptionalGuid(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, out var g))
            return g;
        throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser um UUID.");
    }

    public static List<Guid>? GetOptionalGuidList(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is not JsonArray arr)
            throw ProblemException.BadRequest($"JSON inválido: o valor de '{key}' deve ser uma lista.");

        var list = new List<Guid>(arr.Count);
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonValue v || !v.TryGetValue<string>(out var s) || !Guid.TryParse(s, out var g))
                throw ProblemException.BadRequest($"JSON inválido: '{key}[{i}]' deve ser um UUID.");
            list.Add(g);
        }
        return list;
    }
}
