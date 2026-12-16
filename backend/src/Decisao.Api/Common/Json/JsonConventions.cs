using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Decisao.Api.Common.Json;

/// <summary>
/// The scale of a decimal of the API: written as a string with this many digits after the
/// point ("12.50" for numeric(15,2)), rounded half to even. Without it, a decimal is written
/// with the digits it has ("100", "33.3334").
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ScaleAttribute(int digits) : Attribute
{
    public int Digits { get; } = digits;
}

/// <summary>
/// The JSON conventions of the API (docs/01 §5): camelCase in the order of the properties,
/// nulls written, nothing HTML-escaped; decimals as strings with the scale of their column,
/// read from strings or numbers; integers read from numbers or strings; instants as Java
/// writes them (2026-10-25T02:28:28.486282Z); dates as yyyy-MM-dd.
/// </summary>
public static class JsonConventions
{
    public static readonly JsonSerializerOptions Options = Configure(new JsonSerializerOptions());

    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.DictionaryKeyPolicy = null;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.NumberHandling = JsonNumberHandling.Strict;
        options.PropertyNameCaseInsensitive = false;
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip;
        options.AllowTrailingCommas = false;
        options.Converters.Add(new DecimalConverter(null));
        options.Converters.Add(new IntegerConverter<short>(short.MinValue, short.MaxValue, v => (short)v));
        options.Converters.Add(new IntegerConverter<int>(int.MinValue, int.MaxValue, v => (int)v));
        options.Converters.Add(new IntegerConverter<long>(long.MinValue, long.MaxValue, v => v));
        options.Converters.Add(new UuidConverter());
        options.Converters.Add(new DateConverter());
        options.Converters.Add(new InstantConverter());
        // The metadata made at build (ApiJsonContext), never reflection: a type it lacks throws
        options.TypeInfoResolver = ApiJsonContext.Default.WithAddedModifier(ApplyScales);
        return options;
    }

    /// <summary>The metadata of <typeparamref name="T"/> in the options (those of the API by default)</summary>
    public static JsonTypeInfo<T> Info<T>(JsonSerializerOptions? options = null) =>
        (JsonTypeInfo<T>)(options ?? Options).GetTypeInfo(typeof(T));

    /// <summary>The value as JSON, by its static type</summary>
    public static string Serialize<T>(T value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(value, Info<T>(options));

    /// <summary>The value as JSON, by the type it is at run time (an object of the history, of a CRUD resource)</summary>
    public static string SerializeAs(object value, JsonSerializerOptions? options = null) =>
        JsonSerializer.Serialize(value, (options ?? Options).GetTypeInfo(value.GetType()));

    public static byte[] SerializeToUtf8Bytes<T>(T value, JsonSerializerOptions? options = null) =>
        JsonSerializer.SerializeToUtf8Bytes(value, Info<T>(options));

    public static JsonNode? ToNode<T>(T value, JsonSerializerOptions? options = null) =>
        JsonSerializer.SerializeToNode(value, Info<T>(options));

    public static T? Deserialize<T>(string json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize(json, Info<T>(options));

    public static T? Deserialize<T>(ReadOnlySpan<byte> json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize(json, Info<T>(options));

    public static T? Deserialize<T>(Stream json, JsonSerializerOptions? options = null) =>
        JsonSerializer.Deserialize(json, Info<T>(options));

    public static T? Deserialize<T>(JsonNode json, JsonSerializerOptions? options = null) =>
        json.Deserialize(Info<T>(options));

    /// <summary>
    /// A JSON object of the members in their order, each value written by the type it is at run
    /// time (as the anonymous objects of before were): what a view builds instead of new { ... },
    /// which has no metadata made at build
    /// </summary>
    public static JsonObject Object(params ReadOnlySpan<(string Key, object? Value)> members)
    {
        var o = new JsonObject();
        foreach (var (key, value) in members)
        {
            o[key] = value switch
            {
                null => null,
                JsonNode node => node,
                _ => JsonSerializer.SerializeToNode(value, Options.GetTypeInfo(value.GetType())),
            };
        }
        return o;
    }

    /// <summary>An answer of JSON by the metadata of the API (TypedResults.Json with its JsonTypeInfo)</summary>
    public static Microsoft.AspNetCore.Http.HttpResults.JsonHttpResult<T> Result<T>(T value, int? statusCode = null) =>
        Microsoft.AspNetCore.Http.TypedResults.Json(value, Info<T>(), statusCode: statusCode);

    /// <summary>
    /// Options as System.Text.Json's defaults (PascalCase, no converters) over the metadata of
    /// ApiJsonContext: for the JSON that was written with no options
    /// </summary>
    public static JsonSerializerOptions Defaults(JsonSerializerOptions? like = null)
    {
        var options = like is null ? new JsonSerializerOptions() : new JsonSerializerOptions(like);
        options.TypeInfoResolver = ApiJsonContext.Default;
        return options;
    }

    /// <summary>The [Scale] of a decimal property picks its converter</summary>
    public static void ApplyScales(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }
        foreach (var property in info.Properties)
        {
            var scale = (property.AttributeProvider as MemberInfo)?.GetCustomAttribute<ScaleAttribute>();
            if (scale is null)
            {
                continue;
            }
            if (property.PropertyType == typeof(decimal) || property.PropertyType == typeof(decimal?))
            {
                property.CustomConverter = property.PropertyType == typeof(decimal)
                    ? new DecimalConverter(scale.Digits)
                    : new NullableDecimalConverter(scale.Digits);
            }
        }
    }

    /// <summary>Java's Instant.toString: the fraction in groups of 3 digits, none when zero</summary>
    public static string Instant(DateTime value)
    {
        var t = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        var b = t.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        var ticks = t.Ticks % TimeSpan.TicksPerSecond;
        if (ticks == 0)
        {
            return b + "Z";
        }
        var fraction = (ticks * 100).ToString("D9", CultureInfo.InvariantCulture);
        if (fraction.EndsWith("000000", StringComparison.Ordinal))
        {
            fraction = fraction[..3];
        }
        else if (fraction.EndsWith("000", StringComparison.Ordinal))
        {
            fraction = fraction[..6];
        }
        return b + "." + fraction + "Z";
    }

    /// <summary>An instant with an offset (2026-10-25T02:28:28Z, ...-03:00), or without one as UTC</summary>
    public static DateTime? ParseInstant(string text)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            && text.Length >= 19 && text[10] == 'T')
        {
            return parsed.UtcDateTime;
        }
        return null;
    }

    public static string Scaled(decimal value, int scale) =>
        Math.Round(value, scale, MidpointRounding.ToEven).ToString("F" + scale, CultureInfo.InvariantCulture);

    public static string Plain(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A decimal of the body: a string or a number, kept exactly</summary>
    public static decimal? ParseDecimal(string text) =>
        decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && text.Trim().Length > 0
            ? d
            : null;
}

/// <summary>A decimal: written as a string (with a scale, or with its own digits), read from a string or a number</summary>
public sealed class DecimalConverter(int? scale) : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDecimal(out var number))
        {
            // The digits as written ("10.50" keeps its scale)
            var raw = System.Text.Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan.ToArray());
            return JsonConventions.ParseDecimal(raw) ?? number;
        }
        if (reader.TokenType == JsonTokenType.String && JsonConventions.ParseDecimal(reader.GetString()!) is { } parsed)
        {
            return parsed;
        }
        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(scale is { } s ? JsonConventions.Scaled(value, s) : JsonConventions.Plain(value));
}

public sealed class NullableDecimalConverter(int scale) : JsonConverter<decimal?>
{
    private readonly DecimalConverter inner = new(scale);

    public override bool HandleNull => true;

    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.Null ? null : inner.Read(ref reader, typeof(decimal), options);

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            inner.Write(writer, value.Value, options);
        }
    }
}

/// <summary>An integer of the body: a number, or a string with one, within the range of the column</summary>
public sealed class IntegerConverter<T>(long min, long max, Func<long, T> make) : JsonConverter<T>
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        long value;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var n))
        {
            value = n;
        }
        else if (reader.TokenType == JsonTokenType.String
                 && long.TryParse(reader.GetString()!.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s))
        {
            value = s;
        }
        else
        {
            throw new JsonException();
        }
        if (value < min || value > max)
        {
            throw new JsonException();
        }
        return make(value);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
}

/// <summary>A UUID in its 36-character form</summary>
public sealed class UuidConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: 36 } text
            && Guid.TryParseExact(text, "D", out var id))
        {
            return id;
        }
        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("D"));
}

/// <summary>A calendar day as yyyy-MM-dd</summary>
public sealed class DateConverter : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: 10 } text
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return day;
        }
        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
}

/// <summary>An instant (UTC), written as Java does and read with or without an offset</summary>
public sealed class InstantConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && JsonConventions.ParseInstant(reader.GetString()!) is { } t
            ? t
            : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(JsonConventions.Instant(value));
}
