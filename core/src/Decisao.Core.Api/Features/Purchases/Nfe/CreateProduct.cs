using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    private static async Task<Guid> CreateProductFromNfeAsync(
        DbWriteTx tx,
        CallerContext caller,
        ParsedNfeDet det,
        NfeNewProductInput given,
        decimal cost,
        Dictionary<string, Guid> units,
        HashSet<string> usedSkus,
        HashSet<string> usedBarcodes,
        string prefix,
        CancellationToken ct)
    {
        var sku = await AllocateFreeSkuAsync(tx, given.Sku, det.Code, usedSkus, prefix + ".sku", ct);
        var name = !string.IsNullOrWhiteSpace(given.Name) ? LimitRunes(given.Name, 255) : LimitRunes(det.Description, 255);
        var unitCode = det.Unit.Trim().ToUpperInvariant();
        var unitId = given.UnitId
            ?? (units.TryGetValue(unitCode, out var byCode) ? byCode
                : units.TryGetValue("UN", out var un) ? un : (Guid?)null)
            ?? throw ProblemException.Invalid(prefix + ".unitId", "Escolha a unidade do produto.");

        string? barcode = null;
        if (det.ValidGtin() is { } gtin && !usedBarcodes.Contains(gtin))
        {
            var bCmd = tx.Sql("select exists (select 1 from active_product where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and barcode = $2)");
            if (!(bool)(await bCmd.ExecuteScalarAsync([tx.TenantId, gtin], ct))!)
            {
                barcode = gtin;
                usedBarcodes.Add(gtin);
            }
        }

        var prod = new CrudRecord(ProductsEndpoints.ProductSpec);
        prod.Set("kind", "product");
        prod.Set("sku", sku);
        prod.Set("barcode", barcode);
        prod.Set("name", name);
        prod.Set("categoryId", given.CategoryId);
        prod.Set("brandId", given.BrandId);
        prod.Set("unitId", unitId);
        prod.Set("costPrice", Round(cost, 4));
        prod.Set("averageCost", 0m);
        prod.Set("salePrice", FinanceLedgerService.Scale2(given.SalePrice ?? 0m));
        prod.Set("controlsStock", true);
        prod.Set("minStock", 0m);
        prod.Set("ncm", ValidNcm(det.Ncm));
        prod.Set("cest", ValidCest(det.Cest));
        prod.Set("origin", (short)0);
        prod.Set("allowFraction", false);
        prod.Set("tracking", "none");
        prod.Set("tags", Array.Empty<string>());
        prod.Set("active", true);

        await ProductsEndpoints.ProductSpec.Hooks.ValidateAsync(tx, caller, prod, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, prod, ct);
        return prod.Id!.Value;
    }

    private static async Task<string> AllocateFreeSkuAsync(
        DbWriteTx tx,
        string? givenSku,
        string fallbackCode,
        HashSet<string> usedSkus,
        string field,
        CancellationToken ct)
    {
        async Task<bool> TakenAsync(string candidate)
        {
            if (usedSkus.Contains(candidate)) return true;
            var cmd = tx.Sql("select exists (select 1 from active_product where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and sku = $2)");
            return (bool)(await cmd.ExecuteScalarAsync([tx.TenantId, candidate], ct))!;
        }

        if (!string.IsNullOrWhiteSpace(givenSku))
        {
            var sku = LimitRunes(givenSku, 60).ToUpperInvariant();
            if (await TakenAsync(sku))
                throw ProblemException.Invalid(field, "Já existe um produto com este SKU.");
            usedSkus.Add(sku);
            return sku;
        }

        var stem = LimitRunes(fallbackCode, 55).ToUpperInvariant();
        if (stem.Length == 0) stem = "NF";
        for (var i = 1; i < 1000; i++)
        {
            var candidate = i == 1 ? stem : $"{stem}-{i}";
            if (!await TakenAsync(candidate))
            {
                usedSkus.Add(candidate);
                return candidate;
            }
        }
        throw ProblemException.Invalid(field, "Informe o SKU do produto.");
    }

    private static async Task<Dictionary<string, Guid>> LoadUnitsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string companyId,
        CancellationToken ct)
    {
        var units = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var cmd = conn.Sql("select id, code from active_unit where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)", tx);
        await using var r = await cmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
        while (await r.ReadAsync(ct))
            units[r.GetString(1).Trim().ToUpperInvariant()] = r.GetGuid(0);
        return units;
    }
}
