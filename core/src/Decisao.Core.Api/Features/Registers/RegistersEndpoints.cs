using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Registers;

/// <summary>
/// Port of base catalog & finance registers from api/internal/registers and api/internal/finance
/// onto the zero-reflection Native AOT GenericCrudEngine.
/// </summary>
public static class RegistersEndpoints
{
    private const string BrazilianStatesPattern = "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

    private static string? TrimUpper(string s) => s.Trim().ToUpperInvariant();
    private static string? BlankToNull(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string? NormalizeCnpjOrNull(string s)
    {
        var n = DocumentValidator.NormalizeCnpj(s);
        return n.Length == 0 ? null : n;
    }
    private static string? DigitsOrNull(string s)
    {
        var d = DocumentValidator.DigitsOnly(s);
        return d.Length == 0 ? null : d;
    }
    private static string? EmailOrNull(string s)
    {
        var e = DocumentValidator.NormalizeEmail(s);
        return e.Length == 0 ? null : e;
    }

    public static readonly ResourceSpec ColorSpec = new()
    {
        Entity = "Color",
        Table = "color",
        Permission = "colors",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper),
            new("rgb", "rgb", ColumnKind.Text, Pattern: "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})"),
        ],
        SearchJsonFields = ["name"]
    };

    public static readonly ResourceSpec UnitSpec = new()
    {
        Entity = "Unit",
        Table = "unit",
        Permission = "units",
        Fields =
        [
            new("code", "code", ColumnKind.Text, NotBlank: true, MaxLength: 10, Transform: TrimUpper),
            new("description", "description", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("decimals", "decimals", ColumnKind.SmallInt, MinValue: 0, MaxValue: 4, DefaultValue: (short)0),
        ],
        SearchJsonFields = ["code", "description"]
    };

    public static readonly ResourceSpec BrandSpec = new()
    {
        Entity = "Brand",
        Table = "brand",
        Permission = "brands",
        Fields = [new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper)],
        Children =
        [
            new("models", "brand_model", "brand_id", "position, id",
                [new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper)])
        ],
        SearchJsonFields = []
    };

    public static readonly ResourceSpec StoreSpec = new()
    {
        Entity = "Store",
        Table = "store",
        Permission = "stores",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper),
            new("cnpj", "cnpj", ColumnKind.Text, Transform: NormalizeCnpjOrNull),
            new("openingHours", "opening_hours", ColumnKind.Text, MaxLength: 500),
            new("stateRegistration", "state_registration", ColumnKind.Text, MaxLength: 30),
            new("email", "email", ColumnKind.Text, MaxLength: 255, Transform: EmailOrNull),
            new("phone", "phone", ColumnKind.Text, MaxLength: 20),
            new("zipCode", "zip_code", ColumnKind.Text, Pattern: "[0-9]{8}", PatternMessage: "CEP deve ter 8 dígitos.", Transform: DigitsOrNull),
            new("street", "street", ColumnKind.Text, MaxLength: 255),
            new("number", "number", ColumnKind.Text, MaxLength: 20),
            new("complement", "complement", ColumnKind.Text, MaxLength: 255),
            new("district", "district", ColumnKind.Text, MaxLength: 255),
            new("city", "city", ColumnKind.Text, MaxLength: 255),
            new("cityIbgeCode", "city_ibge_code", ColumnKind.Text, Pattern: "[0-9]{7}"),
            new("state", "state", ColumnKind.Text, Pattern: BrazilianStatesPattern, PatternMessage: "UF inválida.", Transform: TrimUpper),
            new("imagePath", "image_path", ColumnKind.Text, Mode: FieldMode.Hidden),
            new("isHeadquarters", "is_headquarters", ColumnKind.Bool, DefaultValue: false),
        ],
        SearchJsonFields = ["name", "cnpj", "city"],
        Hooks = new StoreHooks()
    };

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

    public static readonly ResourceSpec ProductCategorySpec = new()
    {
        Entity = "ProductCategory",
        Table = "product_category",
        Permission = "categories",
        Fields =
        [
            new("parentId", "parent_id", ColumnKind.Uuid),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("slug", "slug", ColumnKind.Text, MaxLength: 255, Pattern: "[a-z0-9]+(-[a-z0-9]+)*", PatternMessage: "Use letras minúsculas, números e hífens.", Transform: BlankToNull),
            new("description", "description", ColumnKind.Text, MaxLength: 5000),
            new("imagePath", "image_path", ColumnKind.Text, Mode: FieldMode.Hidden),
            new("sortOrder", "sort_order", ColumnKind.Int, DefaultValue: 0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name", "slug"],
        Hooks = new ProductCategoryHooks()
    };

    public static readonly ResourceSpec PaymentMethodSpec = new()
    {
        Entity = "PaymentMethod",
        Table = "payment_method",
        Permission = "payment_methods",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other"),
            new("financialAccountId", "financial_account_id", ColumnKind.Uuid),
            new("feePercent", "fee_percent", ColumnKind.Decimal, DecimalScale: 4, MinValue: 0m, MaxValue: 100m, DefaultValue: 0m),
            new("daysToSettle", "days_to_settle", ColumnKind.Int, MinValue: 0, MaxValue: 365, DefaultValue: 0),
            new("maxInstallments", "max_installments", ColumnKind.SmallInt, MinValue: 1, MaxValue: 48, DefaultValue: (short)1),
            new("generatesReceivable", "generates_receivable", ColumnKind.Bool, DefaultValue: false),
            new("allowsChange", "allows_change", ColumnKind.Bool, DefaultValue: false),
            new("availableInPos", "available_in_pos", ColumnKind.Bool, DefaultValue: true),
            new("sortOrder", "sort_order", ColumnKind.Int, DefaultValue: 0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name"],
        Hooks = new PaymentMethodHooks()
    };

    public static readonly ResourceSpec PaymentTermSpec = new()
    {
        Entity = "PaymentTerm",
        Table = "payment_term",
        Permission = "payment_terms",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("installments", "installments", ColumnKind.Json, Required: true),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name"],
        Hooks = new PaymentTermHooks()
    };

    public static readonly ResourceSpec CostCenterSpec = new()
    {
        Entity = "CostCenter",
        Table = "cost_center",
        Permission = "cost_centers",
        Fields =
        [
            new("code", "code", ColumnKind.Text, MaxLength: 50),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["code", "name"]
    };

    public static readonly ResourceSpec FinancialCategorySpec = new()
    {
        Entity = "FinancialCategory",
        Table = "financial_category",
        Permission = "financial_categories",
        Fields =
        [
            new("parentId", "parent_id", ColumnKind.Uuid),
            new("code", "code", ColumnKind.Text, MaxLength: 50),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "income|expense"),
            new("dreGroup", "dre_group", ColumnKind.Text, ExactFilter: true,
                Pattern: "gross_revenue|deductions|cogs|operating_expenses|financial_income|financial_expenses|other"),
            new("isSystem", "is_system", ColumnKind.Bool, Mode: FieldMode.ReadOnly, DefaultValue: false),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["code", "name"],
        Hooks = new FinancialCategoryHooks()
    };

    public static readonly ResourceSpec FinancialAccountSpec = new()
    {
        Entity = "FinancialAccount",
        Table = "financial_account",
        Permission = "financial_accounts",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("kind", "kind", ColumnKind.Text, Required: true, ExactFilter: true,
                Pattern: "cash|checking|savings|digital_wallet|card_receivables|investment"),
            new("storeId", "store_id", ColumnKind.Uuid),
            new("bankCode", "bank_code", ColumnKind.Text, Pattern: "[0-9]{3}"),
            new("bankName", "bank_name", ColumnKind.Text, MaxLength: 255),
            new("agency", "agency", ColumnKind.Text, MaxLength: 20),
            new("accountNumber", "account_number", ColumnKind.Text, MaxLength: 30),
            new("pixKey", "pix_key", ColumnKind.Text, MaxLength: 255),
            new("openingBalance", "opening_balance", ColumnKind.Decimal, DecimalScale: 2, DefaultValue: 0m),
            new("openingDate", "opening_date", ColumnKind.Date, DefaultToday: true),
            new("currentBalance", "current_balance", ColumnKind.Decimal, Mode: FieldMode.Derived, DecimalScale: 2, DefaultValue: 0m),
            new("color", "color", ColumnKind.Text, Pattern: "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})"),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["name", "bankName"],
        Hooks = new FinancialAccountHooks()
    };

    public static void MapRegistersEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapCrudResource("/v1/colors", ColorSpec, "Colors");
        routes.MapCrudResource("/v1/units", UnitSpec, "Units");
        routes.MapCrudResource("/v1/brands", BrandSpec, "Brands");
        routes.MapPut("/v1/stores/{id:guid}/image", UploadStoreImageAsync)
            .WithTags("Stores").WithSummary("Upload or replace store image");
        routes.MapDelete("/v1/stores/{id:guid}/image", DeleteStoreImageAsync)
            .WithTags("Stores").WithSummary("Remove store image");
        routes.MapCrudResource("/v1/stores", StoreSpec, "Stores");
        routes.MapCrudResource("/v1/warehouses", WarehouseSpec, "Warehouses");

        // Product Categories + /tree + image
        routes.MapGet("/v1/product-categories/tree", GetCategoryTreeAsync)
            .WithTags("ProductCategories")
            .WithSummary("Get hierarchical product category tree");
        routes.MapPut("/v1/product-categories/{id:guid}/image", UploadCategoryImageAsync)
            .WithTags("ProductCategories").WithSummary("Upload or replace product category image");
        routes.MapDelete("/v1/product-categories/{id:guid}/image", DeleteCategoryImageAsync)
            .WithTags("ProductCategories").WithSummary("Remove product category image");
        routes.MapCrudResource("/v1/product-categories", ProductCategorySpec, "ProductCategories");

        routes.MapCrudResource("/v1/payment-methods", PaymentMethodSpec, "PaymentMethods");
        routes.MapCrudResource("/v1/payment-terms", PaymentTermSpec, "PaymentTerms");
        routes.MapCrudResource("/v1/cost-centers", CostCenterSpec, "CostCenters");
        routes.MapCrudResource("/v1/financial-categories", FinancialCategorySpec, "FinancialCategories");
        routes.MapCrudResource("/v1/financial-accounts", FinancialAccountSpec, "FinancialAccounts");
    }

    private static async Task<IResult> GetCategoryTreeAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, ProductCategorySpec.ActionPermission("read"), ct);
        var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand(
                "select id, parent_id, name, slug, description, image_path, sort_order, active from product_category where tenant_id = public.core_tenant($1) order by sort_order, name, id",
                conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            return await GenericCrudEngine.ReadRecordsAsync(cmd, ProductCategorySpec, token);
        }, ct);

        var known = records.Select(r => r.Id!.Value).ToHashSet();
        var byParent = new Dictionary<Guid, List<CrudRecord>>();
        var roots = new List<CrudRecord>();

        foreach (var rec in records)
        {
            var parentId = rec.GetGuid("parentId");
            if (parentId is null || !known.Contains(parentId.Value))
                roots.Add(rec);
            else
            {
                if (!byParent.TryGetValue(parentId.Value, out var children))
                    byParent[parentId.Value] = children = [];
                children.Add(rec);
            }
        }

        var visited = new HashSet<Guid>();
        JsonArray Build(List<CrudRecord> list)
        {
            var arr = new JsonArray();
            foreach (var r in list)
            {
                var id = r.Id!.Value;
                if (!visited.Add(id)) continue;
                var children = byParent.TryGetValue(id, out var sub) ? Build(sub) : new JsonArray();
                arr.Add((JsonNode)new JsonObject
                {
                    ["data"] = GenericCrudEngine.PresentRecord(caller, r, ctx.RequestServices),
                    ["children"] = children
                });
            }
            return arr;
        }

        return Results.Text(Build(roots).ToJsonString(), "application/json");
    }

    private static Task<IResult> UploadStoreImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        UploadEntityImageAsync(ctx, id, StoreSpec, "stores", db, images, ct);

    private static Task<IResult> DeleteStoreImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        DeleteEntityImageAsync(ctx, id, StoreSpec, db, images, ct);

    private static Task<IResult> UploadCategoryImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        UploadEntityImageAsync(ctx, id, ProductCategorySpec, "categories", db, images, ct);

    private static Task<IResult> DeleteCategoryImageAsync(HttpContext ctx, Guid id, DbSession db, ImageService images, CancellationToken ct) =>
        DeleteEntityImageAsync(ctx, id, ProductCategorySpec, db, images, ct);

    private static async Task<IResult> UploadEntityImageAsync(
        HttpContext ctx,
        Guid id,
        ResourceSpec spec,
        string folder,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("update"), ct);
        var key = await images.UploadAsync(ctx.Request, caller.CompanyId, folder, id, ct);

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        var oldPath = existing.GetString("imagePath");
        var updated = existing.Clone();
        updated.Set("imagePath", key);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
        await tx.CommitAsync(ct);

        if (!string.IsNullOrEmpty(oldPath) && oldPath != key)
            await images.Storage.DeleteAsync(oldPath, ct);

        return GenericCrudEngine.WriteRecordResult(caller, updated, ctx.RequestServices);
    }

    private static async Task<IResult> DeleteEntityImageAsync(
        HttpContext ctx,
        Guid id,
        ResourceSpec spec,
        DbSession db,
        ImageService images,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("update"), ct);

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, id, forUpdate: true, ct)
            ?? throw ProblemException.NotFound();

        var oldPath = existing.GetString("imagePath");
        if (!string.IsNullOrEmpty(oldPath))
        {
            var updated = existing.Clone();
            updated.Set("imagePath", null);
            await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
            await tx.CommitAsync(ct);
            await images.Storage.DeleteAsync(oldPath, ct);
        }

        return Results.NoContent();
    }

    private sealed class StoreHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is null)
            {
                await using var plan = tx.CreateCommand("""
                    select p.max_stores from public.subscription s
                    join public.plan p on p.id = s.plan_id
                    where s.company_id = $1 for update of s
                    """);
                plan.Parameters.AddWithValue(caller.CompanyId);
                if (await plan.ExecuteScalarAsync(ct) is int limit)
                {
                    await using var stores = tx.CreateCommand("""
                        select count(*) from store where tenant_id = $1 and deleted_at is null
                        """);
                    stores.Parameters.AddWithValue(caller.TenantId);
                    if (await stores.ExecuteScalarAsync(ct) is long count && count >= limit)
                        throw ProblemException.Conflict("plan_limit", "O plano atingiu o limite de lojas.");
                }
            }

            if (!record.ProvidedFields.Contains("isHeadquarters") && existing is not null)
                record.Set("isHeadquarters", existing.Get("isHeadquarters"));

            var cnpj = record.GetString("cnpj");
            if (!string.IsNullOrEmpty(cnpj) && !DocumentValidator.IsValidCnpj(cnpj))
                throw ProblemException.Invalid("cnpj", "CNPJ inválido.");

            var email = record.GetString("email");
            if (!string.IsNullOrEmpty(email) && !DocumentValidator.IsValidEmail(email))
                throw ProblemException.Invalid("email", "Informe um e-mail válido.");

            if (record.GetBool("isHeadquarters"))
            {
                record.Id ??= Guid.CreateVersion7();
                await using var cmd = tx.CreateCommand("update store set is_headquarters = false where tenant_id = public.core_tenant($1) and is_headquarters and id <> $2");
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(record.Id.Value);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            await using var existsCmd = tx.CreateCommand("select exists (select 1 from warehouse where tenant_id = public.core_tenant($1) and store_id = $2)");
            existsCmd.Parameters.AddWithValue(tx.TenantId);
            existsCmd.Parameters.AddWithValue(record.Id!.Value);
            if ((bool)(await existsCmd.ExecuteScalarAsync(ct))!)
                return;

            var usedCodes = new HashSet<string>(StringComparer.Ordinal);
            await using (var codesCmd = tx.CreateCommand("select code from warehouse where tenant_id = public.core_tenant($1)"))
            {
                codesCmd.Parameters.AddWithValue(tx.TenantId);
                await using var r = await codesCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) usedCodes.Add(r.GetString(0));
            }

            var n = 1;
            string code;
            do { code = $"D{n++:D2}"; } while (usedCodes.Contains(code));

            var wh = new CrudRecord(WarehouseSpec);
            wh.Set("storeId", record.Id.Value);
            wh.Set("code", code);
            wh.Set("name", "Principal");
            wh.Set("isDefault", true);
            wh.Set("allowSale", true);
            wh.Set("active", true);
            await GenericCrudEngine.InsertRecordAsync(tx, wh, ct);
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            try
            {
                await using var cmd = tx.CreateCommand("delete from warehouse where tenant_id = public.core_tenant($1) and store_id = $2");
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(record.Id!.Value);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
            {
                throw new DbConflictException();
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services)
        {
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
                await using var cmd = tx.CreateCommand("update warehouse set is_default = false, updated_at = $1, updated_by = $2 where tenant_id = public.core_tenant($3) and store_id = $4 and is_default and id <> $5");
                cmd.Parameters.AddWithValue(tx.Now);
                cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(storeId.Value);
                cmd.Parameters.AddWithValue(self);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        public async Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetBool("isDefault"))
                throw ProblemException.Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.");

            await using var cmd = tx.CreateCommand("""
                select exists (
                    select 1 from stock_balance
                    where tenant_id = public.core_tenant($1) and warehouse_id = $2 and (quantity <> 0 or reserved_quantity <> 0)
                )
                """);
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(record.Id!.Value);
            if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                throw ProblemException.Conflict("warehouse_not_empty", "O depósito possui estoque e não pode ser excluído.");
        }
    }

    private sealed class PaymentMethodHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var accountId = record.GetGuid("financialAccountId");
            if (accountId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, FinancialAccountSpec, accountId.Value, ct))
                throw ProblemException.Invalid("financialAccountId", "Conta financeira não encontrada.");
        }
    }

    private sealed class PaymentTermHooks : IResourceHooks
    {
        public Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var raw = record.GetString("installments");
            JsonNode? parsed = null;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try { parsed = JsonNode.Parse(raw); }
                catch { parsed = null; }
            }

            if (parsed is not JsonArray arr || arr.Count == 0)
                throw ProblemException.Invalid("installments", "Informe ao menos uma parcela.");

            var errors = new ValidationErrors();
            var normalized = new JsonArray();
            var sum = 0m;
            int? prevDays = null;

            for (var i = 0; i < arr.Count; i++)
            {
                var path = $"installments[{i}]";
                if (arr[i] is not JsonObject item)
                {
                    errors.Add(path, "Objeto inválido.");
                    continue;
                }

                int? days = null;
                if (item.TryGetPropertyValue("days", out var daysNode) && daysNode is JsonValue dv)
                {
                    if (dv.TryGetValue<int>(out var dInt))
                        days = dInt;
                    else if (dv.TryGetValue<string>(out var dStr) && int.TryParse(dStr.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var dParsed))
                        days = dParsed;
                }
                if (!days.HasValue || days.Value < 0)
                    errors.Add($"{path}.days", "Informe um número de dias válido (>= 0).");
                else if (prevDays.HasValue && days.Value <= prevDays.Value)
                    errors.Add($"{path}.days", "Os dias das parcelas devem ser crescentes.");
                else
                    prevDays = days.Value;

                decimal? percent = null;
                if (item.TryGetPropertyValue("percent", out var pctNode) && pctNode is JsonValue pv)
                {
                    if (pv.TryGetValue<decimal>(out var pDec))
                        percent = pDec;
                    else if (pv.TryGetValue<string>(out var pStr) && decimal.TryParse(pStr.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var pParsed))
                        percent = pParsed;
                }
                if (!percent.HasValue || percent.Value <= 0m)
                    errors.Add($"{path}.percent", "O percentual deve ser maior que 0.");
                else
                    sum += percent.Value;

                if (days.HasValue && percent.HasValue && percent.Value > 0m)
                {
                    var pctStr = percent.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                    normalized.Add((JsonNode)new JsonObject
                    {
                        ["days"] = days.Value,
                        ["percent"] = pctStr
                    });
                }
            }

            errors.ThrowIfAny();

            if (sum != 100m)
                throw ProblemException.Invalid("installments", $"A soma dos percentuais deve ser 100 (hoje {sum.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}).");

            record.Set("installments", normalized.ToJsonString());
            return Task.CompletedTask;
        }
    }

    private sealed class ProductCategoryHooks : IResourceHooks
    {
        private const int MaxDepth = 3;

        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(record.GetString("slug")))
                record.Set("slug", DocumentValidator.ToSlug(record.GetString("name") ?? string.Empty));

            var parentId = record.GetGuid("parentId");
            if (parentId is null) return;

            if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, ProductCategorySpec, parentId.Value, ct))
                throw ProblemException.Invalid("parentId", "Categoria pai não encontrada.");

            var depth = 1;
            Guid? cursor = parentId;
            while (cursor.HasValue)
            {
                if (record.Id.HasValue && cursor.Value == record.Id.Value)
                    throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");
                depth++;
                if (depth > MaxDepth)
                    throw ProblemException.Invalid("parentId", $"Máximo de {MaxDepth} níveis.");

                await using var cmd = tx.CreateCommand("select parent_id from product_category where tenant_id = public.core_tenant($1) and id = $2");
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(cursor.Value);
                var val = await cmd.ExecuteScalarAsync(ct);
                cursor = val is Guid g ? g : null;
            }
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services)
        {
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

    private sealed class FinancialCategoryHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            record.Set("isSystem", existing is not null && existing.GetBool("isSystem"));
            var parentId = record.GetGuid("parentId");
            if (parentId is null) return;

            var parent = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, FinancialCategorySpec, parentId.Value, false, ct);
            if (parent is null)
                throw ProblemException.Invalid("parentId", "Categoria pai não encontrada.");

            if (parent.GetString("kind") != record.GetString("kind"))
                throw ProblemException.Invalid("parentId", "A categoria pai deve ser do mesmo tipo.");

            if (record.Id.HasValue)
            {
                Guid? cursor = parentId;
                while (cursor.HasValue)
                {
                    if (cursor.Value == record.Id.Value)
                        throw ProblemException.Invalid("parentId", "A categoria não pode ficar abaixo dela mesma.");
                    await using var pCmd = tx.CreateCommand("select parent_id from financial_category where tenant_id = public.core_tenant($1) and id = $2");
                    pCmd.Parameters.AddWithValue(tx.TenantId);
                    pCmd.Parameters.AddWithValue(cursor.Value);
                    var val = await pCmd.ExecuteScalarAsync(ct);
                    cursor = val is Guid g ? g : null;
                }
            }
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetBool("isSystem"))
                throw ProblemException.Conflict("system_record", "Categorias do sistema não podem ser excluídas.");
            return Task.CompletedTask;
        }
    }

    private sealed class FinancialAccountHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var storeId = record.GetGuid("storeId");
            if (storeId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, StoreSpec, storeId.Value, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var opening = Math.Round(record.GetDecimal("openingBalance"), 2, MidpointRounding.AwayFromZero);
            record.Set("openingBalance", opening);

            if (existing is null)
            {
                record.Set("currentBalance", opening);
                return;
            }

            var oldOpening = existing.GetDecimal("openingBalance");
            if (opening != oldOpening)
            {
                await using var cmd = tx.CreateCommand("select exists (select 1 from financial_transaction where tenant_id = public.core_tenant($1) and account_id = $2)");
                cmd.Parameters.AddWithValue(tx.TenantId);
                cmd.Parameters.AddWithValue(existing.Id!.Value);
                if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                    throw ProblemException.Invalid("openingBalance", "A conta já tem lançamentos: o saldo inicial não pode mais mudar.");
            }

            record.Set("currentBalance", Math.Round(existing.GetDecimal("currentBalance") + opening - oldOpening, 2, MidpointRounding.AwayFromZero));
        }
    }
}
