using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static object? ParseFieldValue(FieldSpec f, JsonNode? node, string path, ValidationErrors errors, bool allowNullPrimitive = false)
    {
        if (node is null)
        {
            if (!allowNullPrimitive && f.DefaultValue is not null &&
                f.Kind is ColumnKind.SmallInt or ColumnKind.Int or ColumnKind.BigInt or ColumnKind.Bool)
            {
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' não pode ser nulo.");
            }
            return null;
        }

        switch (f.Kind)
        {
            case ColumnKind.Text:
                if (node is not JsonValue tv || !tv.TryGetValue<string>(out var s))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um texto.");
                return f.Transform is not null ? f.Transform(s) : s;

            case ColumnKind.Bool:
                if (node is not JsonValue bv || !bv.TryGetValue<bool>(out var b))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser true ou false.");
                return b;

            case ColumnKind.Uuid:
                if (node is not JsonValue uv || !uv.TryGetValue<string>(out var us) || !Guid.TryParse(us, out var g))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um UUID.");
                return g;

            case ColumnKind.SmallInt:
                if (node is not JsonValue sv || !sv.TryGetValue<short>(out var sh))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return sh;

            case ColumnKind.Int:
                if (node is not JsonValue iv || !iv.TryGetValue<int>(out var i))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return i;

            case ColumnKind.BigInt:
                if (node is not JsonValue lv || !lv.TryGetValue<long>(out var l))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return l;

            case ColumnKind.Decimal:
                if (node is JsonValue dv)
                {
                    if (dv.TryGetValue<decimal>(out var dec)) return Math.Round(dec, f.DecimalScale, MidpointRounding.AwayFromZero);
                    if (dv.TryGetValue<string>(out var ds) && decimal.TryParse(ds, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                        return Math.Round(parsedDec, f.DecimalScale, MidpointRounding.AwayFromZero);
                }
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número.");

            case ColumnKind.Date:
                if (node is not JsonValue dtv || !dtv.TryGetValue<string>(out var dtStr) ||
                    !DateOnly.TryParseExact(dtStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dOnly))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser uma data (aaaa-mm-dd).");
                return dOnly;

            case ColumnKind.Instant:
                if (node is not JsonValue insV || !insV.TryGetValue<string>(out var insStr) ||
                    !DateTimeOffset.TryParse(insStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um instante (ISO 8601).");
                return dto;

            case ColumnKind.Json:
                return node.ToJsonString();

            case ColumnKind.TextList:
                if (node is not JsonArray strArr)
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser uma lista.");
                var list = new List<string>(strArr.Count);
                for (var idx = 0; idx < strArr.Count; idx++)
                {
                    if (strArr[idx] is not JsonValue sv2 || !sv2.TryGetValue<string>(out var item))
                        throw ProblemException.BadRequest($"JSON inválido: '{path}[{idx}]' deve ser um texto.");
                    var trimmed = item.Trim();
                    if (trimmed.Length == 0)
                    {
                        if (!f.AllowBlankElements)
                            errors.Add($"{path}[{idx}].<list element>", "não deve estar em branco");
                    }
                    else if (f.MaxLength.HasValue && trimmed.Length > f.MaxLength.Value)
                        errors.Add($"{path}[{idx}].<list element>", $"deve ter no máximo {f.MaxLength.Value} caracteres");
                    list.Add(trimmed);
                }
                return list.ToArray();

            default:
                errors.Add(path, "Tipo não suportado.");
                return null;
        }
    }

    private static void ValidateFieldValue(FieldSpec f, object? value, string path, ValidationErrors errors)
    {
        if (value is null)
        {
            if (f.Required || f.NotBlank)
                errors.Add(path, "não deve ser nulo");
            return;
        }

        if (value is string s)
        {
            if (f.NotBlank && string.IsNullOrWhiteSpace(s))
                errors.Add(path, "não deve estar em branco");
            if (f.MaxLength.HasValue && s.Length > f.MaxLength.Value)
                errors.Add(path, $"deve ter no máximo {f.MaxLength.Value} caracteres");
            if (!string.IsNullOrEmpty(s) && !f.MatchesPattern(s))
                errors.Add(path, f.PatternMessage ?? "formato inválido");
        }
        else if (value is short or int or long or decimal)
        {
            var num = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (f.MinValue.HasValue && num < f.MinValue.Value)
                errors.Add(path, $"deve ser maior ou igual a {f.MinValue.Value}");
            if (f.MaxValue.HasValue && num > f.MaxValue.Value)
                errors.Add(path, $"deve ser menor ou igual a {f.MaxValue.Value}");
        }
    }
}
