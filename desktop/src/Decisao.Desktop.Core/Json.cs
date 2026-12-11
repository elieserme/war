using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisao.Desktop.Core;

/// <summary>The few readings of the JSON of the API the app repeats.</summary>
public static class Json
{
    /// <summary>A scalar as text (a string as is, a number or boolean as written), null for null, an object or an array.</summary>
    public static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        JsonValue v when v.GetValueKind() is JsonValueKind.True => "true",
        JsonValue v when v.GetValueKind() is JsonValueKind.False => "false",
        JsonValue v when v.GetValueKind() is JsonValueKind.Number => v.ToJsonString(),
        _ => null,
    };

    /// <summary>The text of a field, or "" (absent, null, not a scalar).</summary>
    public static string Str(this JsonNode? node, string name) => Text(node?[name]) ?? "";

    public static bool Bool(this JsonNode? node, string name, bool fallback = false) =>
        node?[name] is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? v.GetValue<bool>()
            : fallback;

    public static int Int(this JsonNode? node, string name, int fallback = 0) =>
        node?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<int>(out var n) ? n
        : int.TryParse(Text(node?[name]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed
        : fallback;

    public static JsonArray? Array(this JsonNode? node, string name) => node?[name] as JsonArray;

    public static JsonObject Parse(string text) =>
        JsonNode.Parse(text) as JsonObject ?? throw new FormatException("Era esperado um objeto JSON.");

    /// <summary>A string node, or null when the text is blank (the API takes null for "no value").</summary>
    public static JsonNode? TextOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : JsonValue.Create(value.Trim());

    /// <summary>A time as the API takes it: UTC, ISO with the Z, to the second.</summary>
    public static string Iso(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>An ISO time of the API as the local time of this computer, or null.</summary>
    public static DateTimeOffset? Instant(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToLocalTime()
            : null;

    /// <summary>An ISO time of the API in the format given, local, or "".</summary>
    public static string Local(string? iso, string format = "dd/MM/yyyy HH:mm") =>
        Instant(iso)?.ToString(format, CultureInfo.InvariantCulture) ?? "";
}
