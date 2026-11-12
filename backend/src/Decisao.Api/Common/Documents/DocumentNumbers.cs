using System.Globalization;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Common.Documents;

/// <summary>The numbers of the documents of a company (document_sequence): TIT-000001, PV-000001...</summary>
public static class DocumentNumbers
{
    /// <summary>The next number of the sequence and its code; the row stays locked until the commit</summary>
    public static async Task<(long Number, string Code)> Next(AppDbContext db, string key)
    {
        var sequence = await db.DocumentSequences
            .FromSql($"select * from document_sequence where tenant_id = {db.CurrentTenantId} and key = {key} for update")
            .FirstOrDefaultAsync() ?? throw new InvalidOperationException("no document sequence " + key);
        var number = sequence.NextValue;
        sequence.NextValue = number + 1;
        await db.SaveChangesAsync();
        return (number, sequence.Prefix + number.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Max((int)sequence.Padding, 0), '0'));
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
