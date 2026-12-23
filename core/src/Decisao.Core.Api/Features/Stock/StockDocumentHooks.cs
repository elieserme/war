using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockDocumentsEndpoints
{
    private static async Task ValidateDocumentItemsAsync(DbWriteTx tx, CrudRecord record, string docName, bool forbidTracked, CancellationToken ct)
    {
        var childSpec = record.Spec.Children[0];
        var ids = record.Children[0].Select(r => (Guid)r.Get(childSpec, "productId")!).ToArray();
        var products = await StockService.LoadProductsAsync(tx, ids, ct);
        var seen = new HashSet<Guid>();

        for (var i = 0; i < ids.Length; i++)
        {
            var field = $"items[{i}].productId";
            if (!products.TryGetValue(ids[i], out var p))
                throw ProblemException.Invalid(field, "Produto não encontrado.");
            if (!p.ControlsStock)
                throw ProblemException.Invalid(field, $"{p.Sku} não controla estoque.");
            if (!seen.Add(ids[i]))
                throw ProblemException.Invalid(field, $"Produto repetido na {docName}.");
            if (forbidTracked && p.IsTracked)
                throw ProblemException.Invalid(field, $"{p.Sku} é rastreado por lote ou série: ajuste o estoque dele informando os lotes.");
        }
    }

    private sealed class TransferHooks : IResourceHooks
    {
        public void Present(CallerContext caller, CrudRecord record, JsonObject view) => PresentTransit(record, view);

        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "draft");
            }
            else if (record.Get("number") is null)
            {
                var (number, code) = await tx.NextDocumentNumberAsync("stock_transfer", ct);
                record.Set("number", number);
                record.Set("code", code);
                record.Set("status", "draft");
                record.Set("completedAt", null);
            }

            var fromId = record.GetGuid("fromWarehouseId");
            var toId = record.GetGuid("toWarehouseId");
            await CheckWarehouseAsync(tx, caller, fromId!.Value, ct);
            await CheckWarehouseAsync(tx, caller, toId!.Value, ct);
            await StockService.RequireWarehouseAsync(tx, fromId, "fromWarehouseId", ct);
            await StockService.RequireWarehouseAsync(tx, toId, "toWarehouseId", ct);
            if (fromId == toId)
                throw ProblemException.Invalid("toWarehouseId", "O destino deve ser outro depósito.");

            if (record.Children[0].Count == 0)
                throw ProblemException.Invalid("items", "não deve estar vazio");
            if (record.Children[0].Count > 500)
                throw ProblemException.Invalid("items", "Máximo de 500 itens.");

            await ValidateDocumentItemsAsync(tx, record, "transferência", forbidTracked: false, ct);
            await StockService.CheckItemLotsAsync(tx, record, 0, required: false, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "draft");
            return Task.CompletedTask;
        }
    }

    private sealed class InventoryHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                GenericCrudEngine.RequireEditableStatus(existing, "open");
            }
            else if (record.Get("number") is null)
            {
                var (number, code) = await tx.NextDocumentNumberAsync("inventory_count", ct);
                record.Set("number", number);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("startedAt", null);
                record.Set("closedAt", null);
            }

            var childSpec = InventorySpec.Children[0];
            foreach (var row in record.Children[0])
            {
                row.Set(childSpec, "expectedQuantity", null);
                row.Set(childSpec, "countedQuantity", null);
                row.Set(childSpec, "countedBy", null);
                row.Set(childSpec, "countedAt", null);
            }

            await CheckWarehouseAsync(tx, caller, record.GetGuid("warehouseId")!.Value, ct);
            await StockService.RequireWarehouseAsync(tx, record.GetGuid("warehouseId"), "warehouseId", ct);

            var scope = record.GetString("scope") ?? "full";
            if (scope == "category")
            {
                var catId = record.GetGuid("categoryId");
                if (catId is null || !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.ProductCategorySpec, catId.Value, ct))
                    throw ProblemException.Invalid("categoryId", "Informe uma categoria existente.");
            }

            var selected = scope == "selected";
            if (selected == (record.Children[0].Count == 0))
                throw ProblemException.Invalid("items", selected ? "Informe os produtos da contagem." : "Os itens vêm dos saldos ao iniciar a contagem.");

            await ValidateDocumentItemsAsync(tx, record, "contagem", forbidTracked: true, ct);
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            GenericCrudEngine.RequireEditableStatus(record, "open");
            return Task.CompletedTask;
        }

        public void Present(CallerContext caller, CrudRecord record, JsonObject view)
        {
            if (view["items"] is not JsonArray arr) return;
            foreach (var node in arr)
            {
                if (node is not JsonObject item) continue;
                if (record.GetBool("blind") && record.GetString("status") == "counting")
                    item["expectedQuantity"] = null;
                if (TryGetDec(item["countedQuantity"], out var counted) &&
                    TryGetDec(item["expectedQuantity"], out var expected))
                {
                    item["difference"] = Math.Round(counted - expected, 4, MidpointRounding.AwayFromZero)
                        .ToString("F4", CultureInfo.InvariantCulture);
                }
                else
                {
                    item["difference"] = null;
                }
            }

            static bool TryGetDec(JsonNode? n, out decimal val)
            {
                val = 0m;
                if (n is not JsonValue jv) return false;
                if (jv.TryGetValue<decimal>(out val)) return true;
                return jv.TryGetValue<string>(out var s) &&
                       decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out val);
            }
        }
    }
}
