using System.Globalization;

namespace Decisao.Core.Api.Features.Fiscal;

public static class NfeAccessKey
{
    /// <summary>
    /// Computes the SEFAZ Modulo-11 check digit for a 43-digit NF-e/NFC-e access key prefix.
    /// </summary>
    public static int CheckDigit(string key43)
    {
        if (key43.Length != 43)
            throw new ArgumentException("Chave sem DV deve ter 43 dígitos.", nameof(key43));

        var sum = 0;
        var weight = 2;
        for (var i = key43.Length - 1; i >= 0; i--)
        {
            sum += (key43[i] - '0') * weight;
            weight = weight == 9 ? 2 : weight + 1;
        }

        var rem = sum % 11;
        return rem is 0 or 1 ? 0 : 11 - rem;
    }

    internal static string Generate(
        int ufCode,
        DateTimeOffset issuedAt,
        string emitterCnpj,
        int model,
        int series,
        int number,
        int emissionType,
        int numericCode)
    {
        var cnpjDigits = new string(emitterCnpj.Where(char.IsDigit).ToArray()).PadLeft(14, '0')[..14];
        var prefix = string.Create(
            CultureInfo.InvariantCulture,
            $"{ufCode:D2}{issuedAt:yyMM}{cnpjDigits}{model:D2}{series:D3}{number:D9}{emissionType:D1}{numericCode:D8}");
        var dv = CheckDigit(prefix);
        return prefix + dv.ToString(CultureInfo.InvariantCulture);
    }
}
