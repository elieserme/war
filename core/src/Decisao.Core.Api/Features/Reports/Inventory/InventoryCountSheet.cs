using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportCatalogEntry DefineInventoryCountSheet() =>
        new("inventory-count-sheet", "Folha de contagem", "Itens do inventário para a contagem manual.", "stock.inventory", "portrait",
        [
            new("sku", "SKU", "text"),
            new("barcode", "Código de barras", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("location", "Localização", "text"),
            new("counted", "Contado", "text")
        ], SupportedFormats,
        [
            new("countId", "Inventário", "uuid", Required: true)
        ], "folha-de-contagem") { RequiresCatalogScope = true };

    private static async Task<Dictionary<string, string?>[]> QueryInventoryCountSheetAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var countId = ParseGuid(query["countId"].FirstOrDefault(), "countId")
            ?? throw ProblemException.Invalid("countId", "Obrigatório.");

        {
            var chk = conn.Sql("select 1 from active_inventory_count where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3");
            if (await chk.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, countId], ct) is null)
                throw ProblemException.NotFound("Inventário não encontrado.");
        }

        var rows = new List<Dictionary<string, string?>>();
        var cmd = conn.Sql("""
            select p.sku, p.barcode, p.name, coalesce(u.code, 'UN'), p.location
            from active_inventory_count_item i
            join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where i.tenant_id = $1 and i.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and i.inventory_count_id = $3
            order by p.location nulls last, p.name
            limit 20000
            """);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, countId], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["barcode"] = r.IsDBNull(1) ? null : r.GetString(1),
                ["name"] = r.GetString(2),
                ["unit"] = r.GetString(3),
                ["location"] = r.IsDBNull(4) ? null : r.GetString(4),
                ["counted"] = "_______________"
            });
        }
        return [.. rows];
    }
}
