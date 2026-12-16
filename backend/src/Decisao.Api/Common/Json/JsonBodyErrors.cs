using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Decisao.Api.Common.Problems;

namespace Decisao.Api.Common.Json;

/// <summary>
/// The 400 of a body that does not parse, as the Go API words it: "JSON inválido: o valor de
/// 'models[0].name' deve ser um texto." for a value of another kind, "o corpo deve ser um
/// objeto" for a body that is not an object
/// </summary>
public static partial class JsonBodyErrors
{
    [GeneratedRegex(@"\[(\d+)\]|\.?([^.\[]+)")]
    private static partial Regex Segments();

    public static Problem Of(JsonException error, Type requestType)
    {
        var path = (error.Path ?? "$").TrimStart('$').TrimStart('.');
        if (path.Length == 0)
        {
            return error.Message.Contains("could not be converted", StringComparison.Ordinal)
                ? Problem.BadRequest("JSON inválido: o corpo deve ser um objeto.")
                : Problem.BadRequest("JSON inválido: " + FirstLine(error.Message));
        }
        var (type, shown) = Walk(requestType, path);
        if (type is null)
        {
            return Problem.BadRequest("JSON inválido: " + FirstLine(error.Message));
        }
        return Problem.BadRequest($"JSON inválido: o valor de '{shown}' deve ser {Describe(type)}.");
    }

    private static string FirstLine(string message)
    {
        var cut = message.IndexOf(" Path:", StringComparison.Ordinal);
        return cut > 0 ? message[..cut] : message;
    }

    /// <summary>The type at a path of the body, and the path as the API shows it (a list of scalars by its name)</summary>
    private static (Type? Type, string Shown) Walk(Type root, string path)
    {
        var type = root;
        var shown = "";
        foreach (Match m in Segments().Matches(path))
        {
            if (m.Groups[1].Success)
            {
                var element = ElementOf(type);
                if (element is null)
                {
                    return (null, shown);
                }
                if (IsScalar(element))
                {
                    // A list of texts or ids is one value: its name
                    return (type, shown);
                }
                type = element;
                shown += $"[{m.Groups[1].Value}]";
                continue;
            }
            var name = m.Groups[2].Value.Trim('\'', '[', ']');
            // The properties as the JSON names them, from the metadata made at build (no reflection)
            var property = JsonConventions.Options.TryGetTypeInfo(Underlying(type), out var info) && info.Kind == JsonTypeInfoKind.Object
                ? info.Properties.FirstOrDefault(p => p.Name == name)
                : null;
            if (property is null)
            {
                return (null, shown);
            }
            type = property.PropertyType;
            shown += (shown.Length == 0 ? "" : ".") + name;
        }
        return (type, shown);
    }

    private static Type Underlying(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    private static Type? ElementOf(Type t)
    {
        t = Underlying(t);
        if (t.IsArray)
        {
            return t.GetElementType();
        }
        return t.IsGenericType && typeof(IEnumerable).IsAssignableFrom(t) ? t.GetGenericArguments()[0] : null;
    }

    private static bool IsScalar(Type t)
    {
        t = Underlying(t);
        return t.IsPrimitive || t == typeof(string) || t == typeof(Guid) || t == typeof(decimal)
               || t == typeof(DateOnly) || t == typeof(DateTime);
    }

    public static string Describe(Type t)
    {
        t = Underlying(t);
        if (t == typeof(Guid))
        {
            return "um UUID";
        }
        if (t == typeof(decimal) || t == typeof(double) || t == typeof(float))
        {
            return "um número";
        }
        if (t == typeof(DateOnly))
        {
            return "uma data (aaaa-mm-dd)";
        }
        if (t == typeof(DateTime))
        {
            return "um instante (ISO 8601)";
        }
        if (t == typeof(string))
        {
            return "um texto";
        }
        if (t == typeof(bool))
        {
            return "true ou false";
        }
        if (t == typeof(short) || t == typeof(int) || t == typeof(long))
        {
            return "um número inteiro";
        }
        if (ElementOf(t) is { } element)
        {
            element = Underlying(element);
            return element == typeof(string) ? "uma lista de textos"
                : element == typeof(Guid) ? "uma lista de UUIDs"
                : "uma lista";
        }
        return t == typeof(JsonElement) ? "um valor JSON" : "um objeto";
    }
}
