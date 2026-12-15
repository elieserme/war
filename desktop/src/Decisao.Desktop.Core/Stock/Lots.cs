using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Desktop.Core.Api;
using static Decisao.Desktop.Core.Sales.SaleMath;

namespace Decisao.Desktop.Core.Stock;

/// <summary>A lot or serial number of a line: its code and the quantity that leaves from it (1/10000).</summary>
public sealed record LotEntry(string Code, long Quantity);

/// <summary>Where a lot is: a warehouse of a store and the quantity there.</summary>
public sealed record LotPlace(string WarehouseId, string WarehouseCode, string WarehouseName, string StoreId, string StoreName, long Quantity);

/// <summary>A lot or serial number in the stock (GET /stock/lots), the first to expire first.</summary>
public sealed record LotInfo(string Id, string ProductId, string Name, string Sku, string Kind, string Code, string ExpirationDate,
    string ManufacturingDate, bool Expired, string Location, long Quantity, IReadOnlyList<LotPlace> Places)
{
    public bool Serial => Kind == "serial";

    /// <summary>The quantity in the store (all of it without one).</summary>
    public long QuantityIn(string storeId) => storeId.Length == 0 ? Quantity : Places.Where(p => p.StoreId == storeId).Sum(p => p.Quantity);

    /// <summary>"Centro · DEP (3) · Norte · PRI (1)", the store of now first; "" out of the stock.</summary>
    public string Where(string storeId) => string.Join(" · ", Places
        .Where(p => p.Quantity != 0)
        .OrderByDescending(p => p.StoreId == storeId).ThenBy(p => p.WarehouseCode, StringComparer.OrdinalIgnoreCase)
        .Select(p => $"{p.StoreName} · {p.WarehouseCode}" + (Serial ? "" : $" ({FormatQuantity(p.Quantity)})")));

    public static LotInfo From(JsonNode node) => new(node.Str("id"), node.Str("productId"), node.Str("name"), node.Str("sku"),
        node.Str("kind"), node.Str("code"), node.Str("expirationDate"), node.Str("manufacturingDate"), node.Bool("expired"),
        node.Str("location"), ParseQuantity(node.Str("quantity")),
        (node.Array("balances") ?? []).Where(b => b is not null).Select(b => new LotPlace(b.Str("warehouseId"), b.Str("warehouseCode"),
            b.Str("warehouseName"), b.Str("storeId"), b.Str("storeName"), ParseQuantity(b.Str("quantity")))).ToList());
}

/// <summary>A movement of a lot, with its document and partner (the supplier of a purchase, the customer of a sale or OS).</summary>
public sealed record LotEvent(string OccurredAt, string Direction, string Reason, long Quantity, string DocumentCode, string SourceType,
    string SourceId, string PartnerName, string PartnerDocument, string PartnerRole, string StoreName, string WarehouseCode, string Notes)
{
    public static LotEvent From(JsonNode node) => new(node.Str("occurredAt"), node.Str("direction"), node.Str("reason"),
        ParseQuantity(node.Str("quantity")), node.Str("documentCode"), node.Str("sourceType"), node.Str("sourceId"),
        node.Str("partnerName"), node.Str("partnerDocument"), node.Str("partnerRole"), node.Str("storeName"),
        node.Str("warehouseCode"), node.Str("notes"));
}

public sealed record LotTrace(LotInfo Lot, IReadOnlyList<LotEvent> Events);

/// <summary>
/// Rastreamento por lote ou número de série (docs/04 §6.3) on the desktop, as the web's api/lots.ts:
/// the tracking of a product (none, serial, lot), the lots of a line of the sale (a serial number is
/// one unit, once), the check that they add up to the quantity, and the labels of the path of a lot.
/// </summary>
public static class Lots
{
    public const string None = "none", Serial = "serial", Lot = "lot";

    /// <summary>The tracking of a product as the API keeps it (none on one synced before it existed).</summary>
    public static string TrackingOf(JsonNode? product) => product.Str("tracking") is Serial or Lot ? product.Str("tracking") : None;

    public static bool Tracked(string tracking) => tracking is Serial or Lot;

    public static string Label(string tracking) => tracking switch
    {
        Serial => "Número de série",
        Lot => "Lote e validade",
        _ => "Sem rastreamento",
    };

    /// <summary>A code typed or read: a serial number goes in once; a lot already there takes the quantity more.</summary>
    public static IReadOnlyList<LotEntry> Add(IReadOnlyList<LotEntry> lots, string code, string tracking, long quantity = 10000)
    {
        code = code.Trim();
        if (code.Length == 0)
            return lots;
        var list = lots.ToList();
        var i = list.FindIndex(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            if (tracking != Serial)
                list[i] = list[i] with { Quantity = list[i].Quantity + quantity };
            return list;
        }
        list.Add(new LotEntry(code, tracking == Serial ? 10000 : quantity));
        return list;
    }

    public static long Total(IReadOnlyList<LotEntry> lots) => lots.Sum(l => l.Quantity);

    /// <summary>What is wrong with the lots of a line, or null: none given, a code twice, or a sum other than the quantity.</summary>
    public static string? Problem(string tracking, long quantity, IReadOnlyList<LotEntry> lots)
    {
        if (!Tracked(tracking))
            return null;
        if (lots.Count == 0)
            return tracking == Serial ? "faltam os números de série" : "falta o lote";
        if (lots.Select(l => l.Code.ToUpperInvariant()).Distinct().Count() != lots.Count)
            return "um código aparece duas vezes";
        if (Total(lots) != quantity)
            return $"{(tracking == Serial ? "as séries somam" : "os lotes somam")} {FormatQuantity(Total(lots))} de {FormatQuantity(quantity)}";
        return null;
    }

    /// <summary>"L1 (6), L2 (4)" or "SN1, SN2".</summary>
    public static string Summary(IReadOnlyList<LotEntry> lots, string tracking) => tracking == Serial
        ? string.Join(", ", lots.Select(l => l.Code))
        : string.Join(", ", lots.Select(l => $"{l.Code} ({FormatQuantity(l.Quantity)})"));

    /// <summary>The lots as the API takes them (a serial number is 1).</summary>
    public static JsonArray Body(IReadOnlyList<LotEntry> lots, string tracking)
    {
        var array = new JsonArray();
        foreach (var lot in lots)
            array.Add(new JsonObject { ["code"] = lot.Code, ["quantity"] = QuantityText(tracking == Serial ? 10000 : lot.Quantity) });
        return array;
    }

    /// <summary>The lots of an item of the API.</summary>
    public static IReadOnlyList<LotEntry> Of(JsonNode? item) =>
        (item.Array("lots") ?? []).Where(l => l is not null)
            .Select(l => new LotEntry(l.Str("code"), l.Str("quantity").Length > 0 ? ParseQuantity(l.Str("quantity")) : 10000)).ToList();

    /// <summary>Expired, expiring in 30 days, or "" (fine, or no expiration).</summary>
    public static string ExpirationState(string date, DateTime today)
    {
        if (!DateOnly.TryParseExact(date.Length >= 10 ? date[..10] : date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return "";
        var now = DateOnly.FromDateTime(today);
        if (day < now)
            return "vencido";
        return day.DayNumber - now.DayNumber <= 30 ? "vence em breve" : "";
    }

    /// <summary>"2026-12-31" as "31/12/2026"; "" without a day.</summary>
    public static string Day(string date) => date.Length < 10 ? "" : $"{date[8..10]}/{date[5..7]}/{date[..4]}";

    /// <summary>"31/12/2026" (and "vencido" or "vence em breve"), "" without expiration.</summary>
    public static string Expiration(string date, DateTime today)
    {
        if (date.Length < 10)
            return "";
        var text = Day(date);
        var state = ExpirationState(date, today);
        return state.Length > 0 ? $"{text} ({state})" : text;
    }

    public static string Reason(string reason) => reason switch
    {
        "initial" => "Saldo inicial",
        "purchase" => "Compra",
        "sale" => "Venda",
        "sale_return" => "Devolução de venda",
        "service_order" => "Ordem de serviço",
        "service_order_return" => "Devolução de OS",
        "adjustment" => "Ajuste",
        "transfer_in" => "Transferência (entrada)",
        "transfer_out" => "Transferência (saída)",
        "inventory" => "Inventário",
        "loss" => "Perda",
        "internal_use" => "Uso interno",
        "reversal" => "Estorno",
        _ => reason,
    };

    public static string PartnerRole(string role) => role switch { "supplier" => "Fornecedor", "customer" => "Cliente", _ => "Parceiro" };

    static string Query(params (string Name, string? Value)[] parts) =>
        string.Join('&', parts.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}"));

    static List<LotInfo> List(JsonNode? answer) =>
        answer is JsonArray rows ? rows.Where(r => r is not null).Select(r => LotInfo.From(r!)).ToList() : [];

    /// <summary>The lots of the product with stock in the store, the first to expire first (online: the lots are not in the sync).</summary>
    public static async Task<List<LotInfo>> AvailableAsync(ApiClient api, string productId, string storeId, CancellationToken ct = default) =>
        List(await api.GetAsync("/stock/lots?" + Query(("productId", productId), ("storeId", storeId), ("inStock", "true"), ("size", "100")), ct)
            .ConfigureAwait(false));

    /// <summary>The lots of a product still in the stock, anywhere.</summary>
    public static async Task<List<LotInfo>> SearchAsyncByProduct(ApiClient api, string productId, CancellationToken ct = default) =>
        List(await api.GetAsync("/stock/lots?" + Query(("productId", productId), ("inStock", "true"), ("size", "100")), ct)
            .ConfigureAwait(false));

    /// <summary>The lots by code or by the name, SKU or barcode of the product.</summary>
    public static async Task<List<LotInfo>> SearchAsync(ApiClient api, string text, bool inStock, CancellationToken ct = default) =>
        List(await api.GetAsync("/stock/lots?" + Query(("q", text.Trim()), ("inStock", inStock ? "true" : null), ("size", "100")), ct)
            .ConfigureAwait(false));

    /// <summary>The lots of exactly this code (a serial number read).</summary>
    public static async Task<List<LotInfo>> ByCodeAsync(ApiClient api, string code, CancellationToken ct = default) =>
        List(await api.GetAsync("/stock/lots?" + Query(("code", code.Trim()), ("size", "20")), ct).ConfigureAwait(false));

    public static async Task<LotTrace> TraceAsync(ApiClient api, string id, CancellationToken ct = default)
    {
        var answer = await api.GetAsync($"/stock/lots/{Uri.EscapeDataString(id)}/trace", ct).ConfigureAwait(false)
            ?? throw new FormatException("A API não devolveu o caminho do lote.");
        var lot = answer["lot"] ?? throw new FormatException("A API não devolveu o lote.");
        return new LotTrace(LotInfo.From(lot), (answer.Array("events") ?? []).Where(e => e is not null).Select(e => LotEvent.From(e!)).ToList());
    }
}
