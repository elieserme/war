using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private readonly record struct AdjustmentLine(
        int Index, Guid ProductId, string? Direction, decimal? Quantity, decimal? NewQuantity,
        decimal? UnitCost, string? Notes, JsonNode? LotsNode);

    // Keep the original indices for validation errors even when writes are sorted by product.
    private static async Task<(Guid WarehouseId, string Reason, List<AdjustmentLine> Items)> ReadAdjustmentAsync(
        HttpContext ctx, CancellationToken ct)
    {
        JsonObject? body;
        try
        {
            using var sr = new StreamReader(ctx.Request.Body, leaveOpen: true);
            var raw = (await sr.ReadToEndAsync(ct)).Trim();
            if (raw.Length == 0)
                throw ProblemException.Invalid("adjustment", "Corpo da requisição obrigatório.");
            body = JsonNode.Parse(raw) as JsonObject;
        }
        catch (ProblemException) { throw; }
        catch (JsonException)
        {
            throw ProblemException.BadRequest("JSON inválido.");
        }
        if (body is null)
            throw ProblemException.Invalid("adjustment", "Objeto JSON esperado.");

        var errors = new ValidationErrors();
        Guid? warehouseId = null;
        if (body["warehouseId"] is JsonValue wVal && wVal.TryGetValue<string>(out var wStr) && Guid.TryParse(wStr, out var wGuid))
            warehouseId = wGuid;
        else
            errors.Add("warehouseId", "não deve ser nulo");

        var reason = (body["reason"] as JsonValue)?.TryGetValue<string>(out var rStr) == true ? rStr?.Trim() : null;
        if (reason is not ("adjustment" or "loss" or "internal_use" or "initial"))
            errors.Add("reason", "Use adjustment, loss, internal_use ou initial.");

        var itemsArr = body["items"] as JsonArray;
        if (itemsArr is null || itemsArr.Count == 0)
            errors.Add("items", "não deve estar vazio");
        else if (itemsArr.Count > 500)
            errors.Add("items", "tamanho deve ser entre 0 e 500");
        var parsedItems = new List<AdjustmentLine>();
        if (itemsArr is not null)
        {
            for (var i = 0; i < itemsArr.Count; i++)
            {
                var path = $"items[{i}]";
                if (itemsArr[i] is not JsonObject itemObj)
                {
                    errors.Add(path, "não deve ser nulo");
                    continue;
                }

                Guid? pid = null;
                if (itemObj["productId"] is JsonValue pVal && pVal.TryGetValue<string>(out var pStr) && Guid.TryParse(pStr, out var pGuid))
                    pid = pGuid;
                else
                    errors.Add($"{path}.productId", "não deve ser nulo");

                string? dir = null;
                if (itemObj["direction"] is JsonValue dVal && dVal.TryGetValue<string>(out var dStr) && !string.IsNullOrWhiteSpace(dStr))
                {
                    dir = dStr.Trim();
                    if (dir is not (StockService.DirectionIn or StockService.DirectionOut))
                        errors.Add($"{path}.direction", "Use 'in' ou 'out'.");
                }

                decimal? qty = null;
                if (TryReadOptionalDecimal(itemObj, "quantity", out var qParsed))
                {
                    qty = qParsed;
                    if (qty.HasValue && qty.Value <= 0m)
                        errors.Add($"{path}.quantity", "deve ser maior que 0");
                }
                else
                {
                    errors.Add($"{path}.quantity", "valor decimal inválido");
                }

                decimal? newQty = null;
                if (TryReadOptionalDecimal(itemObj, "newQuantity", out var nqParsed))
                {
                    newQty = nqParsed;
                    if (newQty.HasValue && newQty.Value < 0m)
                        errors.Add($"{path}.newQuantity", "não pode ser negativo");
                }
                else
                {
                    errors.Add($"{path}.newQuantity", "valor decimal inválido");
                }

                decimal? unitCost = null;
                if (TryReadOptionalDecimal(itemObj, "unitCost", out var ucParsed))
                {
                    unitCost = ucParsed;
                    if (unitCost.HasValue && unitCost.Value < 0m)
                        errors.Add($"{path}.unitCost", "não pode ser negativo");
                }
                else
                {
                    errors.Add($"{path}.unitCost", "valor decimal inválido");
                }

                string? notes = null;
                if (itemObj["notes"] is JsonValue nVal && nVal.TryGetValue<string>(out var nStr))
                {
                    notes = nStr;
                    if (notes.Length > 5000)
                        errors.Add($"{path}.notes", "máximo de 5000 caracteres");
                }

                itemObj.TryGetPropertyValue("lots", out var lotsNode);

                if (pid.HasValue)
                    parsedItems.Add(new AdjustmentLine(i, pid.Value, dir, qty, newQty, unitCost, notes, lotsNode));
            }
        }
        errors.ThrowIfAny();
        return (warehouseId!.Value, reason!, parsedItems);
    }

    private static bool TryReadOptionalDecimal(JsonObject obj, string key, out decimal? value)
    {
        value = null;
        if (!obj.TryGetPropertyValue(key, out var node) || node is null)
            return true;
        if (node is JsonValue v)
        {
            if (v.TryGetValue<string>(out var s))
            {
                if (string.IsNullOrWhiteSpace(s)) return true;
                if (decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                {
                    value = d;
                    return true;
                }
                return false;
            }
            if (v.TryGetValue<decimal>(out var dec))
            {
                value = dec;
                return true;
            }
        }
        return false;
    }
}
