using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Decisao.Api.Core;

// Bean Validation of the request bodies, with its messages in pt-BR: a failure answers 422
// validation_error with the path of the field (user.email, items[0].quantity)

[AttributeUsage(AttributeTargets.Property)]
public abstract class RuleAttribute : Attribute
{
    // The message of a failure; null when the value passes
    public abstract string? Check(object? value);
}

public sealed class NotNullAttribute : RuleAttribute
{
    public override string? Check(object? value) => value is null ? "não deve ser nulo" : null;
}

public sealed class NotBlankAttribute : RuleAttribute
{
    public override string? Check(object? value) =>
        value is null || (value is string text && string.IsNullOrWhiteSpace(text)) ? "não deve estar em branco" : null;
}

public sealed class NotEmptyAttribute : RuleAttribute
{
    public override string? Check(object? value) => value switch
    {
        null => "não deve estar vazio",
        string text when text.Length == 0 => "não deve estar vazio",
        ICollection collection when collection.Count == 0 => "não deve estar vazio",
        _ => null,
    };
}

public sealed class SizeAttribute(int min = 0, int max = int.MaxValue) : RuleAttribute
{
    public int Max => max;

    public override string? Check(object? value)
    {
        int? length = value switch
        {
            string text => text.Length,
            ICollection collection => collection.Count,
            _ => null,
        };
        return length is { } n && (n < min || n > max) ? $"tamanho deve ser entre {min} e {max}" : null;
    }
}

public sealed class MinAttribute(long min) : RuleAttribute
{
    public override string? Check(object? value) =>
        value is not null && Convert.ToDecimal(value, CultureInfo.InvariantCulture) < min
            ? $"deve ser maior que ou igual à {min}" : null;
}

public sealed class MaxAttribute(long max) : RuleAttribute
{
    public override string? Check(object? value) =>
        value is not null && Convert.ToDecimal(value, CultureInfo.InvariantCulture) > max
            ? $"deve ser menor que ou igual à {max}" : null;
}

public sealed class DecimalMinAttribute(string min, bool inclusive = true) : RuleAttribute
{
    public override string? Check(object? value)
    {
        if (value is null)
        {
            return null;
        }
        var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        var limit = decimal.Parse(min, CultureInfo.InvariantCulture);
        return inclusive
            ? number < limit ? $"deve ser maior que ou igual à {min}" : null
            : number <= limit ? $"deve ser maior que {min}" : null;
    }
}

public sealed class DecimalMaxAttribute(string max, bool inclusive = true) : RuleAttribute
{
    public override string? Check(object? value)
    {
        if (value is null)
        {
            return null;
        }
        var number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        var limit = decimal.Parse(max, CultureInfo.InvariantCulture);
        return inclusive
            ? number > limit ? $"deve ser menor que ou igual à {max}" : null
            : number >= limit ? $"deve ser menor que {max}" : null;
    }
}

public sealed class DigitsAttribute(int integer, int fraction) : RuleAttribute
{
    public override string? Check(object? value)
    {
        if (value is not decimal number)
        {
            return null;
        }
        var text = Math.Abs(number).ToString(CultureInfo.InvariantCulture);
        var parts = text.Split('.');
        var integerDigits = parts[0].TrimStart('0').Length;
        var fractionDigits = parts.Length > 1 ? parts[1].TrimEnd('0').Length : 0;
        return integerDigits > integer || fractionDigits > fraction
            ? $"valor numérico fora do limite (<{integer} dígitos>.<{fraction} dígitos> esperados)" : null;
    }
}

public sealed class PatternAttribute(string regexp) : RuleAttribute
{
    private readonly Regex regex = new("^(?:" + regexp + ")$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string? Message { get; init; }

    public override string? Check(object? value) =>
        value is string text && !regex.IsMatch(text) ? Message ?? $"deve corresponder a \"{regexp}\"" : null;
}

public sealed class EmailAttribute : RuleAttribute
{
    private static readonly Regex Local = new(@"^[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+(\.[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+)*$");
    private static readonly Regex Domain = new(@"^([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$");

    public override string? Check(object? value)
    {
        if (value is not string text || text.Length == 0)
        {
            return null;
        }
        var at = text.LastIndexOf('@');
        var valid = at > 0 && at < text.Length - 1 && Local.IsMatch(text[..at]) && Domain.IsMatch(text[(at + 1)..]);
        return valid ? null : "deve ser um endereço de e-mail bem formado";
    }
}

public sealed class PastAttribute : RuleAttribute
{
    public override string? Check(object? value) => value switch
    {
        DateOnly date when date >= Clock.Today() => "deve ser uma data passada",
        DateTimeOffset instant when instant >= DateTimeOffset.UtcNow => "deve ser uma data passada",
        _ => null,
    };
}

public sealed class AssertTrueAttribute : RuleAttribute
{
    public override string? Check(object? value) => value is false ? "deve ser verdadeiro" : null;
}

/// <summary>@Valid: the object, or each element of the list, is validated too</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ValidAttribute : Attribute
{
    // List<@NotNull X>: a null element is refused
    public bool ElementsNotNull { get; init; }
}

/// <summary>Rules of each text of a list: List&lt;@NotBlank @Size(max = 50) String&gt;</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ElementsAttribute : Attribute
{
    public bool NotBlank { get; init; }
    public int MaxLength { get; init; } = int.MaxValue;
}

public static class Validator
{
    private sealed record Field(PropertyInfo Property, string Name, RuleAttribute[] Rules, ValidAttribute? Valid,
        ElementsAttribute? Elements);

    private static readonly ConcurrentDictionary<Type, Field[]> Fields = new();

    /// <summary>422 with every failure of the object</summary>
    public static void Check(object? value)
    {
        var errors = new Errors();
        Validate(value, "", errors);
        errors.Check();
    }

    public static void Validate(object? value, string prefix, Errors errors)
    {
        if (value is null)
        {
            return;
        }
        foreach (var field in FieldsOf(value.GetType()))
        {
            var current = field.Property.GetValue(value);
            var path = prefix + field.Name;
            foreach (var rule in field.Rules)
            {
                if (rule.Check(current) is { } message)
                {
                    errors.Add(path, message);
                }
            }
            if (field.Elements is { } elements && current is IEnumerable<string?> texts)
            {
                var i = 0;
                foreach (var text in texts)
                {
                    var at = $"{path}[{i++}].<list element>";
                    if (elements.NotBlank && string.IsNullOrWhiteSpace(text))
                    {
                        errors.Add(at, "não deve estar em branco");
                    }
                    if (text is not null && text.Length > elements.MaxLength)
                    {
                        errors.Add(at, $"tamanho deve ser entre 0 e {elements.MaxLength}");
                    }
                }
            }
            if (field.Valid is null || current is null)
            {
                continue;
            }
            if (current is IEnumerable list and not string)
            {
                var i = 0;
                foreach (var each in list)
                {
                    if (each is null)
                    {
                        if (field.Valid.ElementsNotNull)
                        {
                            errors.Add($"{path}[{i}]", "não deve ser nulo");
                        }
                    }
                    else
                    {
                        Validate(each, $"{path}[{i}].", errors);
                    }
                    i++;
                }
            }
            else
            {
                Validate(current, path + ".", errors);
            }
        }
    }

    private static Field[] FieldsOf(Type type) => Fields.GetOrAdd(type, t => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Select(p => new Field(p, p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonCamel(p.Name),
            p.GetCustomAttributes<RuleAttribute>(true).ToArray(), p.GetCustomAttribute<ValidAttribute>(),
            p.GetCustomAttribute<ElementsAttribute>()))
        .Where(f => f.Rules.Length > 0 || f.Valid is not null || f.Elements is not null)
        .ToArray());

    private static string JsonCamel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
