using System.Text.RegularExpressions;

namespace Decisao.Api.Core;

/// <summary>
/// Brazilian documents and codes checked by the registers (04 §11.7): CPF, CNPJ (numeric or
/// alphanumeric), GTIN, UF and CEP. Values are compared without punctuation.
/// </summary>
public static partial class Documents
{
    public static readonly HashSet<string> States =
    [
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB", "PR", "PE", "PI",
        "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO",
    ];

    // 12.ABC.345/01DE-35 -> 12ABC34501DE35
    public static string? NormalizeCnpj(string? cnpj) =>
        cnpj is null ? null : NotAlphanumeric().Replace(cnpj, "").ToUpperInvariant();

    // 123.456.789-09 -> 12345678909; letters are kept for the alphanumeric CNPJ
    public static string? Digits(string? value) => string.IsNullOrWhiteSpace(value) ? null : NormalizeCnpj(value);

    public static string? OnlyDigits(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : NotDigit().Replace(value, "");

    public static bool IsValidCnpj(string? cnpj)
    {
        if (cnpj is null || !CnpjShape().IsMatch(cnpj) || cnpj.Distinct().Count() == 1)
        {
            return false;
        }
        return CnpjDigit(cnpj, 12) == cnpj[12] - '0' && CnpjDigit(cnpj, 13) == cnpj[13] - '0';
    }

    private static int CnpjDigit(string cnpj, int length)
    {
        var sum = 0;
        var weight = length - 7;
        for (var i = 0; i < length; i++)
        {
            sum += (cnpj[i] - '0') * weight;
            weight = weight == 2 ? 9 : weight - 1;
        }
        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }

    public static bool IsValidCpf(string? cpf)
    {
        if (cpf is null || !CpfShape().IsMatch(cpf) || cpf.Distinct().Count() == 1)
        {
            return false;
        }
        return CpfDigit(cpf, 9) == cpf[9] - '0' && CpfDigit(cpf, 10) == cpf[10] - '0';
    }

    private static int CpfDigit(string cpf, int length)
    {
        var sum = 0;
        for (var i = 0; i < length; i++)
        {
            sum += (cpf[i] - '0') * (length + 1 - i);
        }
        var rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }

    // GTIN-8, 12, 13 or 14 with its check digit
    public static bool IsValidGtin(string? gtin)
    {
        if (gtin is null || !GtinShape().IsMatch(gtin))
        {
            return false;
        }
        var sum = 0;
        for (int i = gtin.Length - 2, weight = 3; i >= 0; i--, weight = 4 - weight)
        {
            sum += (gtin[i] - '0') * weight;
        }
        return (10 - sum % 10) % 10 == gtin[^1] - '0';
    }

    public static bool IsValidState(string? state) => state is not null && States.Contains(state);

    public static bool IsValidZipCode(string? zipCode) => zipCode is not null && ZipShape().IsMatch(zipCode);

    public static string? NormalizeEmail(string? email) => email?.Trim().ToLowerInvariant();

    [GeneratedRegex("[^0-9A-Za-z]")]
    private static partial Regex NotAlphanumeric();

    [GeneratedRegex("[^0-9]")]
    private static partial Regex NotDigit();

    [GeneratedRegex("^[0-9A-Z]{12}[0-9]{2}$")]
    private static partial Regex CnpjShape();

    [GeneratedRegex("^[0-9]{11}$")]
    private static partial Regex CpfShape();

    [GeneratedRegex("^([0-9]{8}|[0-9]{12,14})$")]
    private static partial Regex GtinShape();

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex ZipShape();
}
