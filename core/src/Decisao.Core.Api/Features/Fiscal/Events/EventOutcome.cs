using System.Globalization;
using System.Text;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static (string Status, string Messages) EventOutcome(WorkerFiscalEventResponse response)
    {
        var code = response.StatusCode.ToString(CultureInfo.InvariantCulture);
        return (response.Approved ? "registered" : "rejected", MakeMessagesArray((code, response.Reason, null)).ToJsonString());
    }

    private static async Task<string?> StoreEventXmlAsync(
        IFileStorage storage, string companyId, Guid eventId, string? xml, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var path = $"tenants/{companyId}/fiscal/event/{eventId}.xml";
        await storage.PutAsync(path, Encoding.UTF8.GetBytes(xml), "application/xml", "private, max-age=86400", ct);
        return path;
    }

    // The pending reservation is already committed. Keep worker and file I/O outside this transaction.
    private static async Task SaveEventStateAsync(
        DbSession db, CallerContext caller, Guid id, string newStatus, string? newProtocol,
        string newMessages, string? newXmlPath, DateTimeOffset? nextCheckAt, CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await tx.Sql("""
            update fiscal_event
            set status = $1,
                protocol = $2,
                messages = $3::jsonb,
                xml_path = coalesce($4, xml_path),
                next_check_at = $5,
                updated_at = $6,
                updated_by = $7
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $8 and deleted_at is null)
              and id = $9
            """).ExecuteAsync([
            newStatus,
            newProtocol,
            PgSql.Typed(NpgsqlDbType.Jsonb, newMessages),
            newXmlPath,
            nextCheckAt.HasValue ? (object)nextCheckAt.Value : DBNull.Value,
            tx.Now,
            caller.UserId,
            caller.CompanyId,
            id
        ], ct);
        await tx.CommitAsync(ct);
    }
}
