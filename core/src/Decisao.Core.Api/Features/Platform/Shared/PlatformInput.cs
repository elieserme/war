using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformShared
{
    public static readonly HashSet<string> ValidStates = new(StringComparer.Ordinal)
    {
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG",
        "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO"
    };

    public static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct, bool allowEmpty = false)
    {
        string raw;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true))
            raw = (await reader.ReadToEndAsync(ct)).Trim();

        if (raw.Length == 0)
        {
            if (allowEmpty) return new JsonObject();
            throw ProblemException.BadRequest("Corpo JSON obrigatório.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(raw);
        }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }

        if (node is not JsonObject obj)
        {
            if (allowEmpty && node is null) return new JsonObject();
            throw ProblemException.BadRequest("Objeto JSON esperado.");
        }

        return obj;
    }

    public static string? GetString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node is JsonValue val && val.TryGetValue<string>(out var s))
            return s;
        return node.ToString();
    }

    public static bool HasProperty(JsonObject obj, string key) => obj.ContainsKey(key);

    public static bool TryGetDecimal(JsonObject obj, string key, out decimal? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d))
            {
                value = d;
                return true;
            }
            if (v.TryGetValue<double>(out var dbl))
            {
                value = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
                return true;
            }
            if (v.TryGetValue<string>(out var str))
            {
                if (string.IsNullOrWhiteSpace(str))
                    return true;
                if (decimal.TryParse(str.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }
        return false;
    }

    public static bool TryGetInt(JsonObject obj, string key, out int? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<int>(out var i))
            {
                value = i;
                return true;
            }
            if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
            {
                value = (int)l;
                return true;
            }
            if (v.TryGetValue<string>(out var str))
            {
                if (string.IsNullOrWhiteSpace(str))
                    return true;
                if (int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }
            }
        }
        return false;
    }

    public static bool TryGetBool(JsonObject obj, string key, out bool? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v)
        {
            if (v.TryGetValue<bool>(out var b))
            {
                value = b;
                return true;
            }
            if (v.TryGetValue<string>(out var str) && bool.TryParse(str.Trim(), out var parsed))
            {
                value = parsed;
                return true;
            }
        }
        return false;
    }

    public static bool TryGetGuid(JsonObject obj, string key, out Guid? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v && v.TryGetValue<string>(out var str))
        {
            if (string.IsNullOrWhiteSpace(str))
                return true;
            if (Guid.TryParse(str.Trim(), out var g))
            {
                value = g;
                return true;
            }
        }
        return false;
    }

    public static bool TryGetDateTimeOffset(JsonObject obj, string key, out DateTimeOffset? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;

        if (node is JsonValue v && v.TryGetValue<string>(out var str))
        {
            if (string.IsNullOrWhiteSpace(str))
                return true;
            if (DateTimeOffset.TryParse(str.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal, out var dt))
            {
                value = dt.ToUniversalTime();
                return true;
            }
        }
        return false;
    }

    public static void CheckText(ValidationErrors errors, string field, string? value, int max, bool required = true)
    {
        if (required && string.IsNullOrWhiteSpace(value))
            errors.Add(field, value is null ? "não deve ser nulo" : "não deve estar em branco");
        else if (value is not null && value.EnumerateRunes().Count() > max)
            errors.Add(field, $"tamanho deve ser entre 0 e {max}");
    }

    public static void CheckMoney(ValidationErrors errors, string field, decimal? value, decimal max)
    {
        if (value is null)
            errors.Add(field, "não deve ser nulo");
        else if (value <= 0m)
            errors.Add(field, "deve ser maior que 0");
        else if (value != Math.Round(value.Value, 2))
            errors.Add(field, "no máximo 2 casas decimais");
        else if (value > max)
            errors.Add(field, "deve ser menor que ou igual à " + FormatMoney(max));
    }

    public static string? BlankNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
