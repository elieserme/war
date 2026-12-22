using System.Text;
using System.Text.RegularExpressions;

namespace Decisao.Api.Common.Validation;

/// <summary>The Brazilian documents: CNPJ (alphanumeric since 2026), CPF, GTIN, CEP and states</summary>
public static partial class Cnpj
{
    public static readonly string[] States =
    [
        "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG",
        "PA", "PB", "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO",
    ];

    /// <summary>Checks the expected shape of the tenant's company identifier.</summary>
    [GeneratedRegex("^[0-9A-Z]{12}[0-9]{2}$")]
    private static partial Regex TenantShape();

    /// <summary>The shape of a tenant id (the CNPJ of the company)</summary>
    public static bool IsValidTenant(string company) => TenantShape().IsMatch(company);

    /// <summary>The letters and digits of a CNPJ, in upper case</summary>
    public static string Normalize(string cnpj)
    {
        var b = new StringBuilder(cnpj.Length);
        foreach (var c in cnpj)
        {
            if (c is >= '0' and <= '9' or >= 'A' and <= 'Z')
            {
                b.Append(c);
            }
            else if (c is >= 'a' and <= 'z')
            {
                b.Append((char)(c - 'a' + 'A'));
            }
        }
        return b.ToString();
    }

    /// <summary>Extracts digits before validating a formatted document.</summary>
    public static string OnlyDigits(string value)
    {
        var b = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is >= '0' and <= '9')
            {
                b.Append(c);
            }
        }
        return b.ToString();
    }

    /// <summary>Rejects repeated-digit placeholders during document validation.</summary>
    private static bool AllSame(string text) => text.All(c => c == text[0]);

    /// <summary>Validates the normalized CNPJ and its check digits.</summary>
    public static bool IsValid(string cnpj)
    {
        if (cnpj.Length != 14 || AllSame(cnpj))
        {
            return false;
        }
        for (var i = 0; i < 14; i++)
        {
            var c = cnpj[i];
            var digit = c is >= '0' and <= '9';
            if ((i < 12 && !digit && c is not (>= 'A' and <= 'Z')) || (i >= 12 && !digit))
            {
                return false;
            }
        }
        return Digit(cnpj, 12) == cnpj[12] - '0' && Digit(cnpj, 13) == cnpj[13] - '0';
    }

    /// <summary>Computes the next CNPJ check digit from the supplied prefix.</summary>
    private static int Digit(string cnpj, int length)
    {
        int sum = 0, weight = length - 7;
        for (var i = 0; i < length; i++)
        {
            sum += (cnpj[i] - '0') * weight;
            weight = weight == 2 ? 9 : weight - 1;
        }
        var rest = sum % 11;
        return rest >= 2 ? 11 - rest : 0;
    }

    /// <summary>A CNPJ with its two check digits, from the 12 first characters</summary>
    public static string WithDigits(string base12)
    {
        var value = base12.ToUpperInvariant();
        for (var k = 0; k < 2; k++)
        {
            value += Digit(value, value.Length).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return value;
    }

    /// <summary>Checks CPF length, repeated digits and check digits.</summary>
    public static bool IsValidCpf(string cpf)
    {
        if (cpf.Length != 11 || AllSame(cpf) || cpf.Any(c => c is < '0' or > '9'))
        {
            return false;
        }
        // Computes a CPF check digit for the specified prefix length.
        int Check(int length)
        {
            var sum = 0;
            for (var i = 0; i < length; i++)
            {
                sum += (cpf[i] - '0') * (length + 1 - i);
            }
            var rest = sum * 10 % 11;
            return rest == 10 ? 0 : rest;
        }
        return Check(9) == cpf[9] - '0' && Check(10) == cpf[10] - '0';
    }

    /// <summary>Validates a trade item number against its check digit.</summary>
    public static bool IsValidGtin(string gtin)
    {
        var n = gtin.Length;
        if ((n != 8 && (n < 12 || n > 14)) || gtin.Any(c => c is < '0' or > '9'))
        {
            return false;
        }
        int sum = 0, weight = 3;
        for (var i = n - 2; i >= 0; i--)
        {
            sum += (gtin[i] - '0') * weight;
            weight = 4 - weight;
        }
        return (10 - sum % 10) % 10 == gtin[n - 1] - '0';
    }

    /// <summary>Checks the state abbreviation against supported Brazilian jurisdictions.</summary>
    public static bool IsValidState(string state) => States.Contains(state);

    /// <summary>Checks the postal code format independently of address lookup.</summary>
    public static bool IsValidZipCode(string zip) => zip.Length == 8 && zip.All(c => c is >= '0' and <= '9');
}
