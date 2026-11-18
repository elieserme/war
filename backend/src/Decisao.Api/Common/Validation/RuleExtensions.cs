using System.Globalization;
using System.Text.RegularExpressions;
using FluentValidation;

namespace Decisao.Api.Common.Validation;

/// <summary>
/// The rules of the API as FluentValidation rules, with the messages of the Go API (those of
/// Hibernate Validator in pt-BR): "não deve ser nulo", "não deve estar em branco", "tamanho
/// deve ser entre 0 e 255"... A rule other than NotNull and NotBlank passes on null, so a
/// field is checked only when it comes.
/// </summary>
public static partial class RuleExtensions
{
    public const string NullMessage = "não deve ser nulo";
    public const string BlankMessage = "não deve estar em branco";
    public const string EmptyMessage = "não deve estar vazio";
    public const string EmailMessage = "deve ser um endereço de e-mail bem formado";

    public static IRuleBuilderOptions<T, TProperty> Required<T, TProperty>(this IRuleBuilder<T, TProperty> rule) =>
        rule.Must(v => v is not null).WithMessage(NullMessage);

    public static IRuleBuilderOptions<T, string?> NotBlank<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(v => !string.IsNullOrWhiteSpace(v)).WithMessage(BlankMessage);

    public static IRuleBuilderOptions<T, string?> MaxLength<T>(this IRuleBuilder<T, string?> rule, int max) =>
        rule.Size(0, max);

    public static IRuleBuilderOptions<T, string?> Size<T>(this IRuleBuilder<T, string?> rule, int min, int max) =>
        rule.Must(v => v is null || (v.Length >= min && v.Length <= max)).WithMessage($"tamanho deve ser entre {min} e {max}");

    public static IRuleBuilderOptions<T, IReadOnlyCollection<TItem>?> Count<T, TItem>(
        this IRuleBuilder<T, IReadOnlyCollection<TItem>?> rule, int min, int max) =>
        rule.Must(v => v is null || (v.Count >= min && v.Count <= max)).WithMessage($"tamanho deve ser entre {min} e {max}");

    public static IRuleBuilderOptions<T, IReadOnlyCollection<TItem>?> NotEmptyList<T, TItem>(
        this IRuleBuilder<T, IReadOnlyCollection<TItem>?> rule) =>
        rule.Must(v => v is { Count: > 0 }).WithMessage(EmptyMessage);

    public static IRuleBuilderOptions<T, string?> Email<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(v => string.IsNullOrEmpty(v) || IsEmail(v)).WithMessage(EmailMessage);

    public static IRuleBuilderOptions<T, string?> Pattern<T>(this IRuleBuilder<T, string?> rule, string pattern, string? message = null)
    {
        var regex = new Regex("^(?:" + pattern + ")$", RegexOptions.CultureInvariant);
        return rule.Must(v => v is null || regex.IsMatch(v)).WithMessage(message ?? $"deve corresponder a \"{pattern}\"");
    }

    public static IRuleBuilderOptions<T, TNumber?> AtLeast<T, TNumber>(this IRuleBuilder<T, TNumber?> rule, TNumber min)
        where TNumber : struct, IComparable<TNumber> =>
        rule.Must(v => v is null || v.Value.CompareTo(min) >= 0)
            .WithMessage("deve ser maior que ou igual à " + Text(min));

    public static IRuleBuilderOptions<T, TNumber?> AtMost<T, TNumber>(this IRuleBuilder<T, TNumber?> rule, TNumber max)
        where TNumber : struct, IComparable<TNumber> =>
        rule.Must(v => v is null || v.Value.CompareTo(max) <= 0)
            .WithMessage("deve ser menor que ou igual à " + Text(max));

    /// <summary>A decimal above a limit: "deve ser maior que 0" (exclusive) or "maior que ou igual à 0"</summary>
    public static IRuleBuilderOptions<T, decimal?> DecimalMin<T>(this IRuleBuilder<T, decimal?> rule, string limit, bool inclusive)
    {
        var bound = decimal.Parse(limit, CultureInfo.InvariantCulture);
        return rule.Must(v => v is null || (inclusive ? v >= bound : v > bound))
            .WithMessage(inclusive ? "deve ser maior que ou igual à " + limit : "deve ser maior que " + limit);
    }

    public static IRuleBuilderOptions<T, decimal?> DecimalMax<T>(this IRuleBuilder<T, decimal?> rule, string limit, bool inclusive)
    {
        var bound = decimal.Parse(limit, CultureInfo.InvariantCulture);
        return rule.Must(v => v is null || (inclusive ? v <= bound : v < bound))
            .WithMessage(inclusive ? "deve ser menor que ou igual à " + limit : "deve ser menor que " + limit);
    }

    /// <summary>numeric(p, s): at most this many digits before and after the point</summary>
    public static IRuleBuilderOptions<T, decimal?> Digits<T>(this IRuleBuilder<T, decimal?> rule, int integer, int fraction) =>
        rule.Must(v => v is null || FitsDigits(v.Value, integer, fraction))
            .WithMessage($"valor numérico fora do limite (<{integer} dígitos>.<{fraction} dígitos> esperados)");

    public static IRuleBuilderOptions<T, DateOnly?> Past<T>(this IRuleBuilder<T, DateOnly?> rule) =>
        rule.Must(v => v is null || v.Value < Clock.Today()).WithMessage("deve ser uma data passada");

    public static IRuleBuilderOptions<T, bool?> True<T>(this IRuleBuilder<T, bool?> rule) =>
        rule.Must(v => v is null || v.Value).WithMessage("deve ser verdadeiro");

    public static bool FitsDigits(decimal value, int integer, int fraction)
    {
        var text = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
        var parts = text.Split('.');
        var whole = parts[0].TrimStart('0').Length;
        var frac = parts.Length > 1 ? parts[1].TrimEnd('0').Length : 0;
        return whole <= integer && frac <= fraction;
    }

    private static string Text<TNumber>(TNumber n) => Convert.ToString(n, CultureInfo.InvariantCulture) ?? "";

    [GeneratedRegex(@"^[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+(\.[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+)*$")]
    private static partial Regex EmailLocal();

    [GeneratedRegex(@"^([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$")]
    private static partial Regex EmailDomain();

    public static bool IsEmail(string text)
    {
        var at = text.LastIndexOf('@');
        return at > 0 && at < text.Length - 1 && EmailLocal().IsMatch(text[..at]) && EmailDomain().IsMatch(text[(at + 1)..]);
    }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();
}
