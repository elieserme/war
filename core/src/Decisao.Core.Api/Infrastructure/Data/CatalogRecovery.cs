using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal static class CatalogRecovery
{
    public static async Task SetDeletedAsync(DbWriteTx tx, ITenantContext caller, CrudRecord record,
        bool deleted, CancellationToken ct)
    {
        var id = record.Id!.Value;
        if (deleted && record.Spec.Table == "brand")
        {
            await using var used = tx.CreateCommand("""
                select exists (select 1 from product where tenant_id = $1 and brand_id = $2)
                """);
            used.Parameters.AddWithValue(caller.TenantId);
            used.Parameters.AddWithValue(id);
            if (await used.ExecuteScalarAsync(ct) is true)
                throw new DbConflictException();
        }

        var next = deleted ? "now()" : "null";
        var expected = deleted ? "is null" : "is not null";
        await using var command = tx.CreateCommand($"""
            update {record.Spec.Table}
            set deleted_at = {next}, updated_by = $3, updated_at = now()
            where tenant_id = $1 and id = $2 and deleted_at {expected}
            """);
        command.Parameters.AddWithValue(caller.TenantId);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(caller.UserId);
        try
        {
            if (await command.ExecuteNonQueryAsync(ct) != 1)
                throw new DbConflictException();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DbConflictException();
        }

        await tx.AuditAsync(record.Spec.Entity, id, deleted ? AuditRevType.Delete : AuditRevType.Create,
            GenericCrudEngine.BuildSnapshotJson(record), ct, restored: !deleted);
    }
}
