using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Registers;

public sealed record BulkPriceRequest(
    Guid[]? ProductIds,
    Guid? CategoryId,
    [property: Required] string Mode,
    [property: Required] decimal? Value);

public sealed record BulkPriceResponse(
    [property: JsonPropertyName("updated")] int Updated);

public sealed record ImageOrderRequest(
    [property: Required] Guid[] ImageIds);

public sealed record ProductImageResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("productId")] Guid ProductId,
    [property: JsonPropertyName("altText")] string? AltText,
    [property: JsonPropertyName("sortOrder")] int SortOrder,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("thumbUrl")] string? ThumbUrl);

/// <summary>
/// Port of api/internal/registers/products.go.
/// </summary>
public static class ProductsEndpoints
{
    public const string ViewCostPermission = "products.view_cost";

    private static string? TrimUpper(string s) => s.Trim().ToUpperInvariant();
    private static string? BlankToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static readonly ResourceSpec ProductSpec = new()
    {
        Entity = "Product",
        Table = "product",
        Permission = "products",
        Fields =
        [
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "product|service", DefaultValue: "product"),
            new("sku", "sku", ColumnKind.Text, NotBlank: true, MaxLength: 60, Transform: TrimUpper),
            new("barcode", "barcode", ColumnKind.Text, Transform: BlankToNull),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("description", "description", ColumnKind.Text, MaxLength: 5000),
            new("categoryId", "category_id", ColumnKind.Uuid),
            new("brandId", "brand_id", ColumnKind.Uuid),
            new("unitId", "unit_id", ColumnKind.Uuid, Required: true),
            new("imagePath", "image_path", ColumnKind.Text, Mode: FieldMode.Hidden),
            new("costPrice", "cost_price", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, DefaultValue: 0m, ReadPermission: ViewCostPermission),
            new("averageCost", "average_cost", ColumnKind.Decimal, Mode: FieldMode.ReadOnly, DecimalScale: 4, DefaultValue: 0m, ReadPermission: ViewCostPermission),
            new("salePrice", "sale_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m, DefaultValue: 0m),
            new("promoPrice", "promo_price", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
            new("promoStartsAt", "promo_starts_at", ColumnKind.Instant),
            new("promoEndsAt", "promo_ends_at", ColumnKind.Instant),
            new("markupPercent", "markup_percent", ColumnKind.Decimal, DecimalScale: 4),
            new("controlsStock", "controls_stock", ColumnKind.Bool, DefaultValue: true),
            new("minStock", "min_stock", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, DefaultValue: 0m),
            new("maxStock", "max_stock", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m),
            new("weightKg", "weight_kg", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m),
            new("widthCm", "width_cm", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
            new("heightCm", "height_cm", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
            new("depthCm", "depth_cm", ColumnKind.Decimal, DecimalScale: 2, MinValue: 0m),
            new("location", "location", ColumnKind.Text, MaxLength: 100),
            new("ncm", "ncm", ColumnKind.Text, Pattern: "[0-9]{8}"),
            new("cest", "cest", ColumnKind.Text, Pattern: "[0-9]{7}"),
            new("cfopDefault", "cfop_default", ColumnKind.Text, Pattern: "[0-9]{4}"),
            new("origin", "origin", ColumnKind.SmallInt, MinValue: 0, MaxValue: 8, DefaultValue: (short)0),
            new("cstCsosn", "cst_csosn", ColumnKind.Text, MaxLength: 4),
            new("serviceCode", "service_code", ColumnKind.Text, MaxLength: 10),
            new("warrantyDays", "warranty_days", ColumnKind.Int, MinValue: 0),
            new("allowFraction", "allow_fraction", ColumnKind.Bool, DefaultValue: false),
            new("tracking", "tracking", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "none|serial|lot", DefaultValue: "none"),
            new("tags", "tags", ColumnKind.TextList, MaxLength: 50, DefaultValue: Array.Empty<string>()),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name", "sku", "barcode"],
        ExtraFilterParams = new HashSet<string>(StringComparer.Ordinal) { "categoryId", "lowStock", "storeId" },
        Hooks = new ProductHooks()
    };

    public static void PushSubcategoriesSql(SqlQueryBuilder qb, string tenantId, Guid categoryId)
    {
        qb.Push("(with recursive tree (id) as (select id from active_product_category where tenant_id = ")
          .BindTenant(tenantId)
          .Push(" and id = ")
          .Bind(categoryId)
          .Push(" union select c.id from active_product_category c join tree t on c.parent_id = t.id where c.tenant_id = ")
          .BindTenant(tenantId, "c.")
          .Push(") select id from tree)");
    }

    public static void MapProductsEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/products/lookup", LookupProductAsync)
            .WithTags("Products")
            .WithSummary("Lookup product by SKU or GTIN/barcode");

        routes.MapPost("/v1/products/bulk-price", BulkPriceAsync)
            .WithTags("Products")
            .WithSummary("Adjust sale prices in bulk by product IDs or category");

        routes.MapPut("/v1/products/{id:guid}/image", UploadMainImageAsync)
            .WithTags("Products")
            .WithSummary("Upload or replace main product image");

        routes.MapDelete("/v1/products/{id:guid}/image", DeleteMainImageAsync)
            .WithTags("Products")
            .WithSummary("Remove main product image");

        routes.MapGet("/v1/products/{id:guid}/images", ListGalleryAsync)
            .WithTags("Products")
            .WithSummary("List product gallery images");

        routes.MapPost("/v1/products/{id:guid}/images", AddGalleryImageAsync)
            .WithTags("Products")
            .WithSummary("Add image to product gallery");

        routes.MapPut("/v1/products/{id:guid}/images/order", ReorderGalleryAsync)
            .WithTags("Products")
            .WithSummary("Reorder product gallery images");

        routes.MapDelete("/v1/products/{id:guid}/images/{imageId:guid}", DeleteGalleryImageAsync)
            .WithTags("Products")
            .WithSummary("Remove image from active_product gallery");

        routes.MapCrudResource("/v1/products", ProductSpec, "Products", joinDetailAccess: true);
    }

    private static async Task<IResult> LookupProductAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("read"), ct);
        var code = (ctx.Request.Query["code"].FirstOrDefault() ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(code))
            throw ProblemException.Invalid("code", "Informe o código (SKU ou código de barras).");

        var record = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand($"""
                select {ProductSpec.SelectColumnList} from active_product
                where tenant_id = $1 and company_uuid = $2 and deleted_at is null
                  and (barcode = $3 or sku = $4)
                order by (barcode = $3) desc limit 1
                """, conn);
            cmd.Parameters.AddWithValue(caller.TenantId);
            cmd.Parameters.AddWithValue(caller.CompanyUuid);
            cmd.Parameters.AddWithValue(code);
            cmd.Parameters.AddWithValue(code.ToUpperInvariant());
            return await GenericCrudEngine.ReadSingleAsync(cmd, ProductSpec, token);
        }, ct);

        if (record is null) throw ProblemException.NotFound();
        return GenericCrudEngine.WriteRecordResult(caller, record, ctx.RequestServices);
    }

    private static async Task<IResult> BulkPriceAsync(HttpContext ctx, BulkPriceRequest req, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);
        if (req.Mode is not ("percent" or "fixed"))
            throw ProblemException.Invalid("mode", "Use 'percent' ou 'fixed'.");
        if (req.Value is null)
            throw ProblemException.Invalid("value", "não deve ser nulo");

        var byIds = req.ProductIds is { Length: > 0 };
        if (byIds == req.CategoryId.HasValue)
            throw ProblemException.Invalid("productIds", "Informe productIds ou categoryId.");

        var isPercent = req.Mode == "percent";
        var delta = req.Value.Value;

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var cols = "id, " + string.Join(", ", ProductSpec.Fields.Select(f => f.SqlColumn));
        var qb = new SqlQueryBuilder($"select {cols} from active_product where tenant_id = ").BindTenant(caller);
        if (byIds)
            qb.Push(" and id = any(").Bind(req.ProductIds!).Push(")");
        else
        {
            qb.Push(" and category_id in ");
            PushSubcategoriesSql(qb, caller.CompanyId, req.CategoryId!.Value);
        }
        qb.Push(" order by id for update");

        List<CrudRecord> list;
        await using (var cmd = qb.BuildCommand(tx.Connection, tx.Transaction))
            list = await GenericCrudEngine.ReadRecordsAsync(cmd, ProductSpec, ct);

        foreach (var product in list)
        {
            var currentPrice = product.GetDecimal("salePrice");
            var next = isPercent
                ? currentPrice * (1m + (delta / 100m))
                : currentPrice + delta;

            if (next < 0m)
                throw ProblemException.Invalid("value", $"O preço de {product.GetString("sku")} ficaria negativo.");

            var changed = product.Clone();
            changed.Set("salePrice", Math.Round(next, 2, MidpointRounding.AwayFromZero));
            await GenericCrudEngine.UpdateRecordAsync(tx, product, changed, ct);
        }

        await tx.CommitAsync(ct);
        return Results.Ok(new BulkPriceResponse(list.Count));
    }

    private static async Task<IResult> UploadMainImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);
        var exists = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            GenericCrudEngine.ExistsAsync(conn, null, caller.CompanyId, ProductSpec, id, token), ct);
        if (!exists) throw ProblemException.NotFound();

        var key = await images.UploadAsync(ctx.Request, caller.CompanyId, "products", id, ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ProductSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var updated = existing.Clone();
        updated.Set("imagePath", key);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        return Results.Text(GenericCrudEngine.PresentRecord(caller, updated, ctx.RequestServices).ToJsonString(), "application/json");
    }

    private static async Task<IResult> DeleteMainImageAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, ProductSpec, id, true, ct)
            ?? throw ProblemException.NotFound();

        var updated = existing.Clone();
        updated.Set("imagePath", null);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ListGalleryAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("read"), ct);
        var list = await LoadGalleryAsync(db, caller.CompanyId, id, images, ct);
        return Results.Ok(list);
    }

    private static async Task<IResult> AddGalleryImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);
        var exists = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            GenericCrudEngine.ExistsAsync(conn, null, caller.CompanyId, ProductSpec, id, token), ct);
        if (!exists) throw ProblemException.NotFound();

        var (key, form) = await images.UploadWithFormAsync(ctx.Request, caller.CompanyId, "products", id, ct);
        var altText = form["altText"].FirstOrDefault();
        if (string.IsNullOrEmpty(altText))
            altText = ctx.Request.Query["altText"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(altText))
            altText = null;

        var imageId = Guid.CreateVersion7();
        int sortOrder;

        await using var tx = await db.BeginWriteAsync(caller, ct);
        if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ProductSpec, id, ct))
            throw ProblemException.NotFound();

        await using (var maxCmd = tx.CreateCommand("select coalesce(max(sort_order) + 1, 0) from active_product_image where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2"))
        {
            maxCmd.Parameters.AddWithValue(caller.CompanyId);
            maxCmd.Parameters.AddWithValue(id);
            sortOrder = Convert.ToInt32(await maxCmd.ExecuteScalarAsync(ct));
        }

        await using (var ins = tx.CreateCommand("""
            insert into product_image (company_uuid, id, product_id, path, alt_text, sort_order, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $7, $8)
            """))
        {
            ins.Parameters.AddWithValue(caller.CompanyId);
            ins.Parameters.AddWithValue(imageId);
            ins.Parameters.AddWithValue(id);
            ins.Parameters.AddWithValue(key);
            ins.Parameters.AddWithValue((object?)altText ?? DBNull.Value);
            ins.Parameters.AddWithValue(sortOrder);
            ins.Parameters.AddWithValue(tx.Now);
            ins.Parameters.AddWithValue(caller.UserId);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);

        var dto = new ProductImageResponse(imageId, id, altText, sortOrder, images.UrlOf(key), images.ThumbUrlOf(key));
        return Results.Json(dto, Infrastructure.Serialization.AppJsonContext.Default.ProductImageResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ReorderGalleryAsync(HttpContext ctx, Guid id, ImageOrderRequest req, DbSession db, ImageService images, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ProductSpec, id, ct))
            throw ProblemException.NotFound();

        var existingIds = new List<Guid>();
        await using (var sel = tx.CreateCommand("select id from active_product_image where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2 order by id for update"))
        {
            sel.Parameters.AddWithValue(caller.CompanyId);
            sel.Parameters.AddWithValue(id);
            await using var r = await sel.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) existingIds.Add(r.GetGuid(0));
        }

        var wantedSorted = req.ImageIds.OrderBy(x => x).ToArray();
        var currentSorted = existingIds.OrderBy(x => x).ToArray();
        if (!wantedSorted.SequenceEqual(currentSorted))
            throw ProblemException.Invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada.");

        for (var i = 0; i < req.ImageIds.Length; i++)
        {
            await using var upd = tx.CreateCommand("update active_product_image set sort_order = $1, updated_at = $2, updated_by = $3 where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5");
            upd.Parameters.AddWithValue(i);
            upd.Parameters.AddWithValue(tx.Now);
            upd.Parameters.AddWithValue(caller.UserId);
            upd.Parameters.AddWithValue(caller.CompanyId);
            upd.Parameters.AddWithValue(req.ImageIds[i]);
            await upd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return Results.Ok(await LoadGalleryAsync(db, caller.CompanyId, id, images, ct));
    }

    private static async Task<IResult> DeleteGalleryImageAsync(HttpContext ctx, Guid id, Guid imageId, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductSpec.ActionPermission("update"), ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var del = tx.CreateCommand("update active_product_image set deleted_at = now(), updated_at = now() where deleted_at is null and tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2 and id = $3");
        del.Parameters.AddWithValue(caller.CompanyId);
        del.Parameters.AddWithValue(id);
        del.Parameters.AddWithValue(imageId);
        var affected = await del.ExecuteNonQueryAsync(ct);
        if (affected == 0) throw ProblemException.NotFound();
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<ProductImageResponse[]> LoadGalleryAsync(DbSession db, string tenantId, Guid productId, ImageService images, CancellationToken ct)
    {
        return await db.ReadAsync(tenantId, async (conn, token) =>
        {
            if (!await GenericCrudEngine.ExistsAsync(conn, null, tenantId, ProductSpec, productId, token))
                throw ProblemException.NotFound();

            await using var cmd = new NpgsqlCommand("""
                select id, product_id, path, alt_text, sort_order
                from active_product_image
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2
                order by sort_order, id
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(productId);
            var list = new List<ProductImageResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                var path = r.GetString(2);
                list.Add(new ProductImageResponse(
                    r.GetGuid(0),
                    r.GetGuid(1),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.GetInt32(4),
                    images.UrlOf(path),
                    images.ThumbUrlOf(path)));
            }
            return list.ToArray();
        }, ct);
    }

    private sealed class ProductHooks : IResourceHooks
    {
        public bool CanSerializeRowIndependently => true;

        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var barcode = record.GetString("barcode");
            if (!string.IsNullOrEmpty(barcode) && !DocumentValidator.IsValidGtin(barcode))
                throw ProblemException.Invalid("barcode", "Código de barras (GTIN) inválido.");

            var unitId = record.GetGuid("unitId");
            if (unitId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.UnitSpec, unitId.Value, ct))
                throw ProblemException.Invalid("unitId", "Unidade não encontrada.");

            var categoryId = record.GetGuid("categoryId");
            if (categoryId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.ProductCategorySpec, categoryId.Value, ct))
                throw ProblemException.Invalid("categoryId", "Categoria não encontrada.");

            var brandId = record.GetGuid("brandId");
            if (brandId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.BrandSpec, brandId.Value, ct))
                throw ProblemException.Invalid("brandId", "Marca não encontrada.");

            var starts = record.GetInstant("promoStartsAt");
            var ends = record.GetInstant("promoEndsAt");
            if (starts.HasValue && ends.HasValue && ends.Value <= starts.Value)
                throw ProblemException.Invalid("promoEndsAt", "O fim da promoção deve ser depois do início.");

            var minStock = record.GetNullableDecimal("minStock");
            var maxStock = record.GetNullableDecimal("maxStock");
            if (minStock.HasValue && maxStock.HasValue && maxStock.Value < minStock.Value)
                throw ProblemException.Invalid("maxStock", "O estoque máximo deve ser maior que o mínimo.");

            var kind = record.GetString("kind") ?? "product";
            if (kind == "service")
            {
                record.Set("controlsStock", false);
                record.Set("tracking", "none");
            }

            var tracking = record.GetString("tracking") ?? "none";
            if (tracking != "none" && !record.GetBool("controlsStock"))
                throw ProblemException.Invalid("tracking", "Só um produto que controla estoque é rastreado por lote ou série.");
            if (tracking == "serial" && record.GetBool("allowFraction"))
                throw ProblemException.Invalid("tracking", "Um produto rastreado por série não vende fração.");

            if (existing is not null)
            {
                var prevTracking = existing.GetString("tracking") ?? "none";
                if (prevTracking != tracking)
                {
                    await using var cmd = tx.CreateCommand("""
                        select exists (select 1 from stock_balance where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2 and (quantity <> 0 or reserved_quantity <> 0))
                            or exists (select 1 from stock_lot_balance where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2 and quantity <> 0)
                        """);
                    cmd.Parameters.AddWithValue(tx.TenantId);
                    cmd.Parameters.AddWithValue(existing.Id!.Value);
                    if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                        throw ProblemException.Invalid("tracking", "O rastreamento só muda com o estoque do produto zerado em todos os depósitos.");
                }
            }

            record.Set("averageCost", existing?.Get("averageCost") ?? 0m);
            if (existing is not null)
                record.Set("imagePath", existing.Get("imagePath"));
            if (!caller.Can(ViewCostPermission) || record.Get("costPrice") is null)
                record.Set("costPrice", existing?.Get("costPrice") ?? 0m);
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            await using var cmd = tx.CreateCommand("update active_product_image set deleted_at = now(), updated_at = now() where deleted_at is null and tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = $2");
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(record.Id!.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, string tenantId)
        {
            var catRaw = query["categoryId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(catRaw))
            {
                if (!Guid.TryParse(catRaw, out var catId))
                    throw ProblemException.BadRequest("Valor inválido no filtro 'categoryId'.");
                where.Push(" and category_id in ");
                PushSubcategoriesSql(where, tenantId, catId);
            }

            if (string.Equals(query["lowStock"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase))
            {
                var storeRaw = query["storeId"].FirstOrDefault();
                Guid? storeId = null;
                if (!string.IsNullOrWhiteSpace(storeRaw))
                {
                    if (!Guid.TryParse(storeRaw, out var sid))
                        throw ProblemException.BadRequest("Valor inválido no filtro 'storeId'.");
                    storeId = sid;
                }

                where.Push(" and controls_stock and coalesce((select sum(b.quantity) from stock_balance b where b.company_uuid = product.company_uuid and b.product_id = product.id");
                if (storeId.HasValue)
                    where.Push(" and b.warehouse_id in (select w.id from active_warehouse w where w.company_uuid = product.company_uuid and w.store_id = ").Bind(storeId.Value).Push(")");
                where.Push("), 0) < min_stock");
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services)
        {
            if (!caller.Can(ViewCostPermission))
            {
                view["costPrice"] = null;
                view["averageCost"] = null;
            }
            var images = services.GetService<ImageService>();
            var path = record.GetString("imagePath");
            view["imageUrl"] = images?.UrlOf(path);
            view["imageThumbUrl"] = images?.ThumbUrlOf(path);
        }

        public void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services)
        {
            var images = services?.GetService<ImageService>();
            var path = record.GetString("imagePath");
            var url = images?.UrlOf(path);
            var thumb = images?.ThumbUrlOf(path);
            if (url is not null) writer.WriteString("imageUrl", url);
            else writer.WriteNull("imageUrl");
            if (thumb is not null) writer.WriteString("imageThumbUrl", thumb);
            else writer.WriteNull("imageThumbUrl");
        }
    }
}
