using System.Globalization;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Documents;

/// <summary>The numbers of the documents of a company (document_sequence): TIT-000001, PV-000001...</summary>
public static class DocumentNumbers
{
    /// <summary>The next number of the sequence and its code; the row stays locked until the commit</summary>
    public static async Task<(long Number, string Code)> Next(AppDbContext db, string key)
    {
        // One statement: the row is locked until the commit, and the number taken is the one before
        var rows = await db.Sql.Rows($"update document_sequence set next_value = next_value + 1 where tenant_id = {db.CurrentTenantId} and key = {key} returning next_value - 1, prefix, padding",
            r => (Number: r.GetInt64(0), Prefix: r.GetString(1), Padding: (int)r.GetFieldValue<short>(2)));
        var (number, prefix, padding) = rows is [var row] ? row : throw new InvalidOperationException("no document sequence " + key);
        return (number, prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Max(padding, 0), '0'));
    }

    public static ProblemException InvalidStatus(string status, string action) =>
        Problem.Conflict("invalid_status", $"Não é possível {action} um documento em {status}.").ToException();

    /// <summary>409 unless the stored document is in one of the statuses that may be changed</summary>
    public static void RequireEditable(string status, params string[] editable)
    {
        if (!editable.Contains(status))
        {
            throw Problem.Conflict("invalid_status", $"Um documento em {status} não pode ser alterado nem excluído.").ToException();
        }
    }
}
