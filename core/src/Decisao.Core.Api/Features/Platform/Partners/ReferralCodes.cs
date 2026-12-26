using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    [GeneratedRegex("^[A-Z0-9-]{3,30}$")]
    private static partial Regex ReferralCodeRegex();

    private static async Task<string> EnsureReferralFreeAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string code,
        Guid excludeId,
        CancellationToken ct)
    {
        var cmd = conn.Sql("select exists (select 1 from platform_partner where referral_code = $1 and id <> $2)", tx);
        if ((bool)(await cmd.ExecuteScalarAsync([code, excludeId], ct) ?? false))
            throw ProblemException.Conflict("referral_code_taken", "Código de indicação já usado por outro parceiro.");
        return code;
    }

    private static async Task<string> GenerateReferralCodeAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string name,
        CancellationToken ct)
    {
        var first = (name + " PARCEIRO").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        var word = new StringBuilder();
        foreach (var ch in first.Normalize(NormalizationForm.FormD).ToUpperInvariant())
        {
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                word.Append(ch);
        }
        if (word.Length > 12) word.Length = 12;
        if (word.Length == 0) word.Append("PARCEIRO");

        for (var i = 0; i < 20; i++)
        {
            var code = $"{word}-{RandomNumberGenerator.GetInt32(10_000):0000}";
            var cmd = conn.Sql("select exists (select 1 from platform_partner where referral_code = $1)", tx);
            if (!(bool)(await cmd.ExecuteScalarAsync([code], ct) ?? false))
                return code;
        }
        throw ProblemException.Conflict("referral_code_taken", "Não foi possível gerar um código livre: informe um.");
    }
}
