using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeNewProductInput(
    string? Sku = null,
    string? Name = null,
    Guid? UnitId = null,
    Guid? CategoryId = null,
    Guid? BrandId = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? SalePrice = null);

public sealed record NfeImportItemInput(
    int Number,
    Guid? ProductId = null,
    NfeNewProductInput? NewProduct = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? NewSalePrice = null);

public sealed record NfeImportRequest(
    string? Xml,
    Guid? SupplierId = null,
    Guid? WarehouseId = null,
    Guid? PaymentTermId = null,
    Guid? FinancialCategoryId = null,
    bool? GeneratePayable = null,
    string? Notes = null,
    NfeImportItemInput[]? Items = null,
    Guid? Id = null);

public static partial class PurchasesParityEndpoints
{
    private static async Task<IResult> ImportNfeAsync(
        HttpContext ctx,
        NfeImportRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        if (string.IsNullOrWhiteSpace(req.Xml))
            throw ProblemException.Invalid("xml", "Envie o XML da NF-e.");

        var note = ParseNfeDocument(req.Xml);

        await using var tx = await db.BeginWriteAsync(caller, ct);

        // The same review may retry after losing the response. A separate review of the
        // same invoice still goes through the company-wide duplicate check below.
        OperationReceipt? operation = null;
        if (req.Id is { } id)
        {
            var body = JsonSerializer.SerializeToNode(req, AppJsonContext.Default.NfeImportRequest)!.AsObject();
            operation = new OperationReceipt(caller, OperationReceipt.Id(body), "purchase_import", id, body);
            if (await operation.ReplayAsync(tx, ct) is { } replay)
                return replay;
        }

        var existing = await FindReceiptAsync(tx.Connection, tx.Transaction, caller.CompanyId, note.Key, ct);
        if (existing is not null)
            throw ProblemException.Conflict("nfe_already_received", $"Esta nota já está no recebimento {existing.Code}.");

        var warehouseId = req.WarehouseId;
        if (warehouseId is null)
        {
            var whCmd = tx.Sql(
                "select id from active_warehouse where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and is_default order by id limit 1");
            if (await whCmd.ExecuteScalarAsync([caller.CompanyId], ct) is Guid defWh)
                warehouseId = defWh;
            else
                throw ProblemException.Invalid("warehouseId", "Informe o depósito de destino.");
        }
        await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);

        var supplierId = await ResolveOrCreateSupplierAsync(tx, caller, req.SupplierId, note.Emit, ct);

        // Explicit choices override automatic matches, but every invoice line must be mapped once.
        NfeImportItemInput[] itemInputs;
        if (req.Items is { Length: > 0 })
        {
            itemInputs = req.Items;
        }
        else
        {
            var autoPreview = await BuildNfePreviewAsync(tx.Connection, caller.CompanyId, req.Xml, note, ct, tx.Transaction);
            var autoList = new NfeImportItemInput[autoPreview.Items.Length];
            var unmatched = new ValidationErrors();
            for (var i = 0; i < autoPreview.Items.Length; i++)
            {
                var pit = autoPreview.Items[i];
                if (pit.Product is null)
                    unmatched.Add($"items[{i}].productId", $"Produto não encontrado automaticamente para o item {pit.Number} ({pit.Description}).");
                else
                    autoList[i] = new NfeImportItemInput(pit.Number, ProductId: pit.Product.Id);
            }
            unmatched.ThrowIfAny();
            itemInputs = autoList;
        }

        var given = new Dictionary<int, int>(itemInputs.Length);
        for (var i = 0; i < itemInputs.Length; i++)
        {
            var it = itemInputs[i];
            if (it.Number < 1 || it.Number > note.Det.Count || !given.TryAdd(it.Number, i))
                throw ProblemException.Invalid($"items[{i}].number", "Item da nota inválido ou repetido.");
            if ((it.ProductId is null) == (it.NewProduct is null))
                throw ProblemException.Invalid($"items[{i}].productId", "Escolha o produto do item ou marque para cadastrar.");
        }

        for (var number = 1; number <= note.Det.Count; number++)
        {
            if (!given.ContainsKey(number))
                throw ProblemException.Invalid("items", $"Falta o produto do item {number} da nota.");
        }

        if (itemInputs.Any(i => i.NewProduct is not null))
            caller.Require("products.create");

        Dictionary<string, Guid> units = itemInputs.Any(i => i.NewProduct is { UnitId: null })
            ? await LoadUnitsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct)
            : [];

        var usedSkus = new HashSet<string>(StringComparer.Ordinal);
        var usedBarcodes = new HashSet<string>(StringComparer.Ordinal);

        var receipt = new CrudRecord(PurchasesEndpoints.ReceiptSpec) { Id = req.Id };
        receipt.Set("supplierId", supplierId);
        receipt.Set("warehouseId", warehouseId.Value);
        receipt.Set("invoiceNumber", LimitRunes(note.Number, 20));
        receipt.Set("invoiceSeries", LimitRunes(note.Series, 5));
        receipt.Set("invoiceKey", note.Key);
        if (note.IssueDay() is { } dayStr && DateOnly.TryParseExact(dayStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var invDate))
            receipt.Set("invoiceDate", invDate);
        var (freight, otherCosts) = note.Costs();
        receipt.Set("freightAmount", freight);
        receipt.Set("otherCosts", otherCosts);
        receipt.Set("generatePayable", req.GeneratePayable ?? true);
        receipt.Set("paymentTermId", req.PaymentTermId);
        receipt.Set("financialCategoryId", req.FinancialCategoryId);
        receipt.Set("notes", string.IsNullOrWhiteSpace(req.Notes) ? null : LimitRunes(req.Notes, 5000));

        var receiptItemSpec = PurchasesEndpoints.ReceiptSpec.Children[0];
        for (var number = 1; number <= note.Det.Count; number++)
        {
            var det = note.Det[number - 1];
            var inputIdx = given[number];
            var input = itemInputs[inputIdx];
            var fieldPrefix = $"items[{inputIdx}]";

            var qty = ParseAmount(det.Quantity);
            if (input.Quantity.HasValue)
            {
                if (input.Quantity.Value <= 0m)
                    throw ProblemException.Invalid(fieldPrefix + ".quantity", "Quantidade inválida.");
                qty = input.Quantity.Value;
            }
            qty = Round(qty, 4);
            if (qty < 0.0001m)
                throw ProblemException.Invalid(fieldPrefix + ".quantity", "Quantidade inválida.");

            var detValue = ParseAmount(det.Value);
            var unitCost = ComputeUnitCost(detValue, qty);
            var productId = input.ProductId
                ?? await CreateProductFromNfeAsync(tx, caller, det, input.NewProduct!, unitCost, units, usedSkus, usedBarcodes, fieldPrefix + ".newProduct", ct);

            var lotsJson = await BuildLotsJsonIfTrackedAsync(tx, det, productId, qty, ct);

            var row = new ChildRow(receiptItemSpec.Fields.Count);
            row.Set(receiptItemSpec, "productId", productId);
            row.Set(receiptItemSpec, "description", LimitRunes(det.Description, 255));
            row.Set(receiptItemSpec, "quantity", qty);
            row.Set(receiptItemSpec, "unitCost", unitCost);
            row.Set(receiptItemSpec, "discountAmount", Round(ParseAmount(det.Discount), 2));
            row.Set(receiptItemSpec, "updateSalePrice", input.NewSalePrice.HasValue);
            row.Set(receiptItemSpec, "newSalePrice", input.NewSalePrice.HasValue ? FinanceLedgerService.Scale2(input.NewSalePrice.Value) : null);
            row.Set(receiptItemSpec, "lots", lotsJson);
            receipt.Children[0].Add(row);
        }

        await PurchasesEndpoints.ReceiptSpec.Hooks.ValidateAsync(tx, caller, receipt, null, ct);
        // Only confirmation may post inventory and payables. Import creates a draft.
        await GenericCrudEngine.InsertRecordAsync(tx, receipt, ct);
        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/purchase-receipts/{receipt.Id!.Value}";
        if (operation is not null)
        {
            var result = GenericCrudEngine.PresentRecord(caller, receipt, ctx.RequestServices);
            var created = await operation.FinishAsync(tx, result, ct, StatusCodes.Status201Created);
            ctx.Response.Headers.Location = location;
            return created;
        }

        await tx.CommitAsync(ct);
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, receipt, ctx.RequestServices, StatusCodes.Status201Created);
    }
}
