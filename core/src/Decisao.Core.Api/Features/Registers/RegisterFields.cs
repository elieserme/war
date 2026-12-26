using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    private const string BrazilianStatesPattern = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

    private static string? TrimUpper(string s) => s.Trim().ToUpperInvariant();
    private static string? BlankToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? NormalizeCnpjOrNull(string s)
    {
        var n = DocumentValidator.NormalizeCnpj(s);
        return n.Length == 0 ? null : n;
    }

    private static string? DigitsOrNull(string s)
    {
        var d = DocumentValidator.DigitsOnly(s);
        return d.Length == 0 ? null : d;
    }

    private static string? EmailOrNull(string s)
    {
        var e = DocumentValidator.NormalizeEmail(s);
        return e.Length == 0 ? null : e;
    }
}
