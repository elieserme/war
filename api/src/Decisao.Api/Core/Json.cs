using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Decisao.Api.Core;

/// <summary>Read only in the API: answered, ignored in the request bodies</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ReadOnlyApiAttribute : Attribute;

/// <summary>Write only in the API: taken from the request bodies, never answered</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class WriteOnlyApiAttribute : Attribute;

/// <summary>Never in the API (both ways), but kept in the history snapshots</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HiddenAttribute : Attribute;

/// <summary>Not kept in the history snapshots (createdAt, createdBy, ...)</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotAuditedAttribute : Attribute;

/// <summary>
/// JSON conventions of the API (01 §5): camelCase, nulls written; money, quantities and
/// percentages (decimal) as strings with the scale of their column ("1234.50"), taken as
/// strings or numbers; instants as Java writes them (2026-10-25T02:28:28.486282Z).
/// </summary>
public static class Json
{
    public static readonly JsonSerializerOptions Api = Create(snapshot: false);

    // The history: everything stored, the read only and hidden fields too
    public static readonly JsonSerializerOptions Snapshot = Create(snapshot: true);

    private static JsonSerializerOptions Create(bool snapshot)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { snapshot ? SnapshotRules : ApiRules } },
            AllowOutOfOrderMetadataProperties = true,
        };
        Configure(options);
        return options;
    }

    /// <summary>The options of ASP.NET's JSON, read by the OpenAPI generator: the same as Api</summary>
    public static void ConfigureHttp(JsonSerializerOptions options)
    {
        // Without AllowReadingFromString, so the schemas show numbers as numbers (strings are taken too)
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ApiRules } };
        Configure(options);
    }

    public static void Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.Converters.Add(new DecimalConverter());
        options.Converters.Add(new InstantConverter());
        options.Converters.Add(new GuidConverter());
    }

    private static void ApiRules(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }
        for (var i = info.Properties.Count - 1; i >= 0; i--)
        {
            var property = info.Properties[i];
            var member = property.AttributeProvider as MemberInfo;
            if (member is null)
            {
                continue;
            }
            if (member.IsDefined(typeof(HiddenAttribute)))
            {
                info.Properties.RemoveAt(i);
            }
            else if (member.IsDefined(typeof(ReadOnlyApiAttribute)))
            {
                property.Set = null;
            }
            else if (member.IsDefined(typeof(WriteOnlyApiAttribute)))
            {
                property.Get = null;
            }
        }
    }

    private static void SnapshotRules(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }
        for (var i = info.Properties.Count - 1; i >= 0; i--)
        {
            var member = info.Properties[i].AttributeProvider as MemberInfo;
            if (member is PropertyInfo property && (member.IsDefined(typeof(NotAuditedAttribute))
                    || member.IsDefined(typeof(WriteOnlyApiAttribute)) || !property.CanWrite))
            {
                info.Properties.RemoveAt(i);
            }
        }
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Api);

    /// <summary>Java's Instant.toString: the fraction in groups of 3 digits, none when zero</summary>
    public static string Instant(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        var ticks = utc.Ticks % TimeSpan.TicksPerSecond;
        var text = utc.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        if (ticks == 0)
        {
            return text + "Z";
        }
        var fraction = (ticks * 100).ToString("D9", CultureInfo.InvariantCulture);
        if (fraction.EndsWith("000000"))
        {
            fraction = fraction[..3];
        }
        else if (fraction.EndsWith("000"))
        {
            fraction = fraction[..6];
        }
        return text + "." + fraction + "Z";
    }
}

public sealed class DecimalConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
            throw new JsonException($"Cannot deserialize value of type `java.math.BigDecimal` from String \"{text}\": not a valid representation");
        }
        return reader.GetDecimal();
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}

public sealed class InstantConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed.ToUniversalTime()
            : throw new JsonException($"Cannot deserialize value of type `java.time.Instant` from String \"{text}\"");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(Json.Instant(value));
}

// Lower case, with a clear message when it does not parse
public sealed class GuidConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        return Guid.TryParse(text, out var parsed) && text!.Length == 36
            ? parsed
            : throw new JsonException($"Cannot deserialize value of type `java.util.UUID` from String \"{text}\": UUID has to be represented by standard 36-char representation");
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("D"));
}
