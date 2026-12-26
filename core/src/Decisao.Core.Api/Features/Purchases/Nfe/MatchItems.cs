using System.Data.Common;
using System.Buffers;
using System.Globalization;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeMatchedProductResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("barcode")] string? Barcode,
    [property: JsonPropertyName("salePrice")] string SalePrice,
    [property: JsonPropertyName("unit")] string Unit);

public sealed record NfeImportItemResponse(
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("barcode")] string? Barcode,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("ncm")] string? Ncm,
    [property: JsonPropertyName("cest")] string? Cest,
    [property: JsonPropertyName("cfop")] string Cfop,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("unitId")] Guid? UnitId,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("unitCost")] string UnitCost,
    [property: JsonPropertyName("discountAmount")] string DiscountAmount,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("product")] NfeMatchedProductResponse? Product,
    [property: JsonPropertyName("match")] string? Match);

public static partial class PurchasesParityEndpoints
{
    private static async Task<NfeImportItemResponse[]> MatchItemsAsync(
        NpgsqlConnection conn, NpgsqlTransaction? tx, string companyId, Guid? partnerId, ParsedNfe note, CancellationToken ct)
    {
        var units = await LoadUnitsAsync(conn, tx, companyId, ct);

        var barcodes = note.Det.Select(d => d.ValidGtin()).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var descriptionsLower = note.Det.Select(d => d.Description.Trim().ToLower(CultureInfo.InvariantCulture)).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var rawCodes = note.Det.Select(d => d.Code.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        var products = new Dictionary<Guid, NfeMatchedProductResponse>();
        var byBarcode = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var byDescription = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var bySupplierCode = new Dictionary<string, Guid>(StringComparer.Ordinal);

        if (barcodes.Length > 0)
        {
            var cmd = conn.Sql("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN')
                from active_product p
                left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                where (p.tenant_id, p.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and p.active and p.deleted_at is null and p.barcode = any($2)
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId, barcodes], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products[p.Id] = p;
                if (p.Barcode is not null) byBarcode.TryAdd(p.Barcode, p.Id);
            }
        }

        if (partnerId.HasValue && descriptionsLower.Length > 0)
        {
            var cmd = conn.Sql("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN'), lower(ri.description)
                from active_product p
                left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                join active_purchase_receipt_item ri on ri.company_uuid = p.company_uuid and ri.product_id = p.id
                join active_purchase_receipt r on r.company_uuid = ri.company_uuid and r.id = ri.receipt_id
                where (p.tenant_id, p.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and p.active and p.deleted_at is null and r.supplier_id = $2 and r.status <> 'cancelled'
                  and lower(ri.description) = any($3)
                order by r.created_at desc
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId, partnerId.Value, descriptionsLower], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products.TryAdd(p.Id, p);
                if (!r.IsDBNull(6)) byDescription.TryAdd(r.GetString(6), p.Id);
            }
        }

        if (partnerId.HasValue && rawCodes.Length > 0)
        {
            var cmd = conn.Sql("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN'), oi.supplier_sku
                from active_product p
                left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                join active_purchase_order_item oi on oi.company_uuid = p.company_uuid and oi.product_id = p.id
                join active_purchase_order o on o.company_uuid = oi.company_uuid and o.id = oi.purchase_order_id
                where (p.tenant_id, p.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and p.active and p.deleted_at is null and o.supplier_id = $2 and oi.supplier_sku = any($3)
                order by o.created_at desc
                """, tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId, partnerId.Value, rawCodes], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products.TryAdd(p.Id, p);
                if (!r.IsDBNull(6)) bySupplierCode.TryAdd(r.GetString(6), p.Id);
            }
        }

        var items = new NfeImportItemResponse[note.Det.Count];
        for (var i = 0; i < note.Det.Count; i++)
        {
            var d = note.Det[i];
            var qty = ParseAmount(d.Quantity);
            var val = ParseAmount(d.Value);
            var unit = d.Unit.Trim().ToUpperInvariant();
            var barcode = d.ValidGtin();
            var code = d.Code.Trim();
            var descLower = d.Description.Trim().ToLower(CultureInfo.InvariantCulture);

            // A barcode takes precedence over the supplier's history and then its catalog code.
            NfeMatchedProductResponse? matched = null;
            string? matchSource = null;
            if (barcode is not null && byBarcode.TryGetValue(barcode, out var byBarId))
            {
                matched = products[byBarId];
                matchSource = "barcode";
            }
            else if (byDescription.TryGetValue(descLower, out var byDescId))
            {
                matched = products[byDescId];
                matchSource = "history";
            }
            else if (code.Length > 0 && bySupplierCode.TryGetValue(code, out var bySupId))
            {
                matched = products[bySupId];
                matchSource = "supplier_code";
            }

            var itemNumber = int.TryParse(d.Number.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedNum)
                ? parsedNum
                : i + 1;

            items[i] = new NfeImportItemResponse(
                Number: itemNumber,
                Code: code,
                Barcode: barcode,
                Description: LimitRunes(d.Description, 255),
                Ncm: ValidNcm(d.Ncm),
                Cest: ValidCest(d.Cest),
                Cfop: d.Cfop.Trim(),
                Unit: unit,
                UnitId: units.TryGetValue(unit, out var uid) ? uid : null,
                Quantity: Fixed(qty, 4),
                UnitCost: Fixed(ComputeUnitCost(val, qty), 4),
                DiscountAmount: Fixed(ParseAmount(d.Discount), 2),
                Total: Fixed(val, 2),
                Product: matched,
                Match: matchSource);
        }
        return items;
    }

    private static NfeMatchedProductResponse ReadMatchedProduct(DbDataReader r) => new(
        Id: r.GetGuid(0),
        Name: r.GetString(1),
        Sku: r.GetString(2),
        Barcode: r.IsDBNull(3) ? null : r.GetString(3),
        SalePrice: Fixed(r.GetDecimal(4), 2),
        Unit: r.GetString(5));
}
