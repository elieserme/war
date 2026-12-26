using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec WarehouseSpec = new()
    {
        Entity = "Warehouse",
        Table = "warehouse",
        Permission = "warehouses",
        StoreJsonField = "storeId",
        Fields =
        [
            new("storeId", "store_id", ColumnKind.Uuid, Required: true),
            new("code", "code", ColumnKind.Text, NotBlank: true, MaxLength: 20, Transform: TrimUpper),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("isDefault", "is_default", ColumnKind.Bool, DefaultValue: false),
            new("allowSale", "allow_sale", ColumnKind.Bool, DefaultValue: true),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["code", "name"],
        Hooks = new WarehouseHooks()
    };

    private sealed class WarehouseHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var storeId = record.GetGuid("storeId");
            if (storeId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, StoreSpec, storeId.Value, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            if (existing is not null && existing.GetBool("isDefault") && !record.GetBool("isDefault"))
                throw ProblemException.Invalid("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão.");

            if (record.GetBool("isDefault"))
            {
                var self = record.Id ?? Guid.Empty;
                await tx.Sql("update active_warehouse set is_default = false, updated_at = $1, updated_by = $2 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null) and store_id = $4 and is_default and id <> $5").ExecuteAsync([
                    tx.Now,
                    tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId,
                    tx.TenantId,
                    storeId.Value,
                    self
                ], ct);
            }
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetBool("isDefault"))
                throw ProblemException.Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.");

            var cmd = tx.Sql("""
                select exists (
                    select 1 from stock_balance
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                      and warehouse_id = $2 and (quantity <> 0 or reserved_quantity <> 0)
                )
                """);
            if ((bool)(await cmd.ExecuteScalarAsync([tx.TenantId, record.Id!.Value], ct))!)
                throw ProblemException.Conflict("warehouse_not_empty", "O depósito possui estoque e não pode ser excluído.");
        }
    }
}
