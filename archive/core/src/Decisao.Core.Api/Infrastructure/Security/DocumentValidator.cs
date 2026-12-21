using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Decisao.Core.Api.Infrastructure.Security;

public static partial class DocumentValidator
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex("^[A-Z0-9]{12}[0-9]{2}$")]
    private static partial Regex AlphanumericCnpjRegex();

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public static bool IsValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && EmailRegex().IsMatch(email.Trim());

    /// <summary>
    /// Strips formatting characters from CNPJ and upper-cases alphanumeric characters (2026 RFB standard).
    /// </summary>
    public static string NormalizeCnpj(string raw)
    {
        var sb = new StringBuilder(14);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    public static string DigitsOnly(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiDigit(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Validates both classic numeric CNPJ and RFB 2026 alphanumeric CNPJ (ASCII - 48 weighted mod 11).
    /// </summary>
    public static bool IsValidCnpj(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cnpj = NormalizeCnpj(raw);
        if (cnpj.Length != 14 || !AlphanumericCnpjRegex().IsMatch(cnpj))
            return false;

        // Reject all identical characters (e.g. 00000000000000)
        if (cnpj.All(c => c == cnpj[0]))
            return false;

        int CalcDigit(ReadOnlySpan<char> slice, ReadOnlySpan<int> weights)
        {
            var sum = 0;
            for (var i = 0; i < weights.Length; i++)
                sum += (slice[i] - '0') * weights[i];
            var rem = sum % 11;
            return rem < 2 ? 0 : 11 - rem;
        }

        ReadOnlySpan<int> w1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        ReadOnlySpan<int> w2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

        var d1 = CalcDigit(cnpj.AsSpan(0, 12), w1);
        var d2 = CalcDigit(cnpj.AsSpan(0, 13), w2);
        return (cnpj[12] - '0') == d1 && (cnpj[13] - '0') == d2;
    }

    public static string CnpjWithDigits(string body12)
    {
        var clean = NormalizeCnpj(body12);
        if (clean.Length != 12)
            throw new ArgumentException("CNPJ body must be 12 alphanumeric characters", nameof(body12));

        static int Digit(ReadOnlySpan<char> slice, ReadOnlySpan<int> weights)
        {
            var sum = 0;
            for (var i = 0; i < weights.Length; i++)
                sum += (slice[i] - '0') * weights[i];
            var rem = sum % 11;
            return rem < 2 ? 0 : 11 - rem;
        }

        ReadOnlySpan<int> w1 = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        ReadOnlySpan<int> w2 = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
        var d1 = Digit(clean, w1);
        var withD1 = clean + (char)('0' + d1);
        var d2 = Digit(withD1, w2);
        return withD1 + (char)('0' + d2);
    }

    public static bool IsValidCpf(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var cpf = DigitsOnly(raw);
        if (cpf.Length != 11 || cpf.All(c => c == cpf[0]))
            return false;

        for (var check = 9; check <= 10; check++)
        {
            var sum = 0;
            for (var i = 0; i < check; i++)
                sum += (cpf[i] - '0') * (check + 1 - i);
            var digit = (sum * 10) % 11;
            if (digit == 10) digit = 0;
            if ((cpf[check] - '0') != digit)
                return false;
        }
        return true;
    }

    public static bool IsUuidV7(Guid id) => id.Version == 7;

    /// <summary>
    /// Validates GTIN-8, GTIN-12, GTIN-13, or GTIN-14 barcode check digits (GS1 mod-10).
    /// </summary>
    public static bool IsValidGtin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (s.Length is not (8 or 12 or 13 or 14) || !s.All(char.IsAsciiDigit))
            return false;

        var sum = 0;
        var len = s.Length;
        for (var i = 0; i < len - 1; i++)
        {
            var digit = s[len - 2 - i] - '0';
            sum += (i % 2 == 0) ? digit * 3 : digit;
        }
        var expected = (10 - (sum % 10)) % 10;
        return (s[^1] - '0') == expected;
    }

    public static string NotUuidV7Message(Guid id) =>
        $"O identificador '{id}' deve ser um UUID version 7 (UUIDv7).";

    /// <summary>
    /// Folds accents and produces lowercase hyphenated slugs matching Go's registers.SlugOf.
    /// Explicit accent folding guarantees identical behavior regardless of host ICU tables.
    /// </summary>
    public static string ToSlug(string text)
    {
        var sb = new StringBuilder(text.Length);
        var prevDash = true;
        foreach (var rawCh in text.Trim().ToLowerInvariant())
        {
            var ch = rawCh switch
            {
                'á' or 'à' or 'â' or 'ã' or 'ä' or 'å' => 'a',
                'é' or 'è' or 'ê' or 'ë' => 'e',
                'í' or 'ì' or 'î' or 'ï' => 'i',
                'ó' or 'ò' or 'ô' or 'õ' or 'ö' => 'o',
                'ú' or 'ù' or 'û' or 'ü' => 'u',
                'ç' => 'c',
                'ñ' => 'n',
                'ý' or 'ÿ' => 'y',
                _ => rawCh
            };

            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                prevDash = false;
            }
            else if (!prevDash)
            {
                sb.Append('-');
                prevDash = true;
            }
        }
        return sb.ToString().TrimEnd('-');
    }
}
