using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Decisao.Core.Api.Infrastructure.Serialization;

/// <summary>
/// Money and quantities travel in the JSON as decimal strings (README D06), as the Go API writes
/// them (api/internal/core/json.go): a column value with the scale of its column, rounded half to
/// even ("12.50" for numeric(15,2)); any other value with the digits it has ("100", "33.3334").
/// </summary>
public static class DecimalText
{
    /// <summary>The value with the scale of its column, rounded half to even (Go's core.Scaled).</summary>
    public static string Scaled(decimal value, int scale)
    {
        var rounded = Math.Round(value, scale, MidpointRounding.ToEven);
        return rounded.ToString("F" + scale.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>The value with the digits it has, trailing zeros included (Go's core.Plain).</summary>
    public static string Plain(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Rewrites, in place, every decimal held by a <see cref="JsonValue"/> of the tree as its
    /// <see cref="Plain"/> string. Values parsed from JSON text (numbers of a request or of a jsonb
    /// column) are left as they are: only the decimals the code put in the tree change.
    /// </summary>
    public static JsonNode? Normalize(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToArray())
                {
                    var child = obj[key];
                    if (child is JsonValue v && TryGetDecimal(v, out var d))
                        obj[key] = JsonValue.Create(Plain(d));
                    else
                        Normalize(child);
                }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    var child = arr[i];
                    if (child is JsonValue v && TryGetDecimal(v, out var d))
                        arr[i] = JsonValue.Create(Plain(d));
                    else
                        Normalize(child);
                }
                break;
        }
        return node;
    }

    /// <summary>Reads a decimal from a JSON number or a decimal string.</summary>
    public static bool TryRead(JsonNode? node, out decimal result)
    {
        result = default;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue(out decimal d)) { result = d; return true; }
        return v.TryGetValue(out string? text) &&
               decimal.TryParse(text?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryGetDecimal(JsonValue value, out decimal result)
    {
        // A value parsed from text holds a JsonElement: GetValue<object>() returns it, not a decimal
        if (value.GetValueKind() == JsonValueKind.Number && value.TryGetValue(out object? boxed) && boxed is decimal d)
        {
            result = d;
            return true;
        }
        result = default;
        return false;
    }
}

/// <summary>
/// System.Text.Json converter of decimal: writes the <see cref="DecimalText.Plain"/> string and
/// reads a string or a number, as Go's core.ParseDecimal does.
/// </summary>
public sealed class DecimalStringJsonConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return reader.GetDecimal();
        if (reader.TokenType == JsonTokenType.String &&
            decimal.TryParse(reader.GetString()?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new JsonException("expected a decimal number or a decimal string");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(DecimalText.Plain(value));
}

/// <summary>
/// Writes a <see cref="JsonObject"/> or <see cref="JsonArray"/> built by the code with its decimals
/// as strings (<see cref="DecimalText.Plain"/>), without changing the tree.
/// </summary>
internal static class DecimalAwareJsonWriter
{
    internal static void WriteNode(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (key, child) in obj)
                {
                    writer.WritePropertyName(key);
                    WriteNode(writer, child);
                }
                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var child in arr)
                    WriteNode(writer, child);
                writer.WriteEndArray();
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out object? boxed) && boxed is decimal d:
                writer.WriteStringValue(DecimalText.Plain(d));
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }
}

/// <summary>JsonObject responses with their decimals as strings (D06).</summary>
public sealed class DecimalAwareJsonObjectConverter : JsonConverter<JsonObject>
{
    public override JsonObject? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonNode.Parse(ref reader) as JsonObject;

    public override void Write(Utf8JsonWriter writer, JsonObject value, JsonSerializerOptions options) =>
        DecimalAwareJsonWriter.WriteNode(writer, value);
}

/// <summary>JsonArray responses with their decimals as strings (D06).</summary>
public sealed class DecimalAwareJsonArrayConverter : JsonConverter<JsonArray>
{
    public override JsonArray? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonNode.Parse(ref reader) as JsonArray;

    public override void Write(Utf8JsonWriter writer, JsonArray value, JsonSerializerOptions options) =>
        DecimalAwareJsonWriter.WriteNode(writer, value);
}
