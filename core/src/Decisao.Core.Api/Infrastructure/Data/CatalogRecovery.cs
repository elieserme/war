using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal static class CatalogRecovery
{
    public static async Task<bool> IsDeletedAsync(DbWriteTx tx, ITenantContext caller, ResourceSpec spec,
        Guid id, CancellationToken ct)
    {
        var command = tx.Sql($"""
            select deleted_at is not null from {spec.Table} where tenant_id = $1 and company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and id = $3 for update
            """);
        return await command.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct) is true;
    }

    public static async Task SetDeletedAsync(DbWriteTx tx, ITenantContext caller, CrudRecord record,
        bool deleted, CancellationToken ct)
    {
        var id = record.Id!.Value;
        if (!deleted && record.Spec.Table == "store")
            await TenantLimits.RequireStoreAsync(tx, caller.TenantId, ct);
        var warehouses = record.Spec.Table == "store"
            ? await WarehouseIdsAsync(tx, caller, id, ct)
            : [];
        if (deleted)
            await WriteWarehouseRevisionsAsync(tx, caller, warehouses, AuditRevType.Delete, ct);
        var next = deleted ? "now()" : "null";
        var expected = deleted ? "is null" : "is not null";
        var command = tx.Sql($"""
            update {record.Spec.Table}
            set deleted_at = {next}, updated_by = $3, updated_at = now()
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and id = $2 and deleted_at {expected}
            """);
        try
        {
            if (await command.ExecuteAsync([caller.CompanyId, id, caller.UserId], ct) != 1)
                throw new DbConflictException();
        }
        catch (PostgresException e) when (e.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }

        await tx.AuditAsync(record.Spec.Entity, id, deleted ? AuditRevType.Delete : AuditRevType.Create,
            GenericCrudEngine.BuildSnapshotJson(record), ct);
        if (!deleted)
            await WriteWarehouseRevisionsAsync(tx, caller, warehouses, AuditRevType.Create, ct);
    }

    private static async Task<List<Guid>> WarehouseIdsAsync(DbWriteTx tx, ITenantContext caller, Guid id, CancellationToken ct)
    {
        var command = tx.Sql("""
            select w.id from warehouse w
            join store s on s.company_uuid = w.company_uuid and s.id = w.store_id
            where w.tenant_id = $1 and w.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and w.store_id = $3 and w.deleted_at is not distinct from s.deleted_at
            order by w.id for update of w
            """);
        await using var reader = await command.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(ct))
            ids.Add(reader.GetGuid(0));
        return ids;
    }

    private static async Task WriteWarehouseRevisionsAsync(DbWriteTx tx, ITenantContext caller, List<Guid> ids,
        AuditRevType action, CancellationToken ct)
    {
        var spec = RegistersEndpoints.WarehouseSpec;
        foreach (var id in ids)
        {
            var warehouse = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction,
                caller.CompanyId, spec, id, false, ct) ?? throw new DbConflictException();
            tx.StartWarehouseRevision();
            await tx.AuditAsync(spec.Entity, id, action, GenericCrudEngine.BuildSnapshotJson(warehouse), ct);
        }
        if (ids.Count > 0)
            tx.StartWarehouseRevision();
    }
}
