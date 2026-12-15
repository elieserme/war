using System.Globalization;
using System.Text.Json;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Features.Finance;

namespace Decisao.Api.Features.Stock;

/// <summary>
/// Tracking of the stock by lot or serial number (04 §6.3). A product with tracking lot or
/// serial moves its stock by lots: each line of a document says which lots (or serial numbers)
/// and how much of each, and every movement keeps them (stock_movement_lot). The balance of each
/// lot in each warehouse (stock_lot_balance) is where the lot is; the movements of a lot, with
/// the documents that made them, are its path from the purchase to the customer. A serial is a
/// lot of one unit: quantity 1, and only in one place at a time.
/// </summary>
public static class Tracking
{
    public const string None = "none";
    public const string Serial = "serial";
    public const string Lot = "lot";
}

/// <summary>A lot (or serial number) of an item, as the body gives it; quantity null is 1 (a serial)</summary>
public sealed class LotInput
{
    public string? Code { get; init; }
    public decimal? Quantity { get; init; }

    /// <summary>yyyy-MM-dd, only on entries (a text, so a bad date is a 422 on the lot)</summary>
    public string? ExpirationDate { get; init; }

    /// <summary>yyyy-MM-dd, only on entries</summary>
    public string? ManufacturingDate { get; init; }
}

/// <summary>A lot of an item as it is kept and answered</summary>
public sealed record LotView(string Code, [property: Scale(4)] decimal Quantity, DateOnly? ExpirationDate, DateOnly? ManufacturingDate);

/// <summary>A lot of a line and its quantity; the dates only on entries</summary>
public sealed record LotQty(string Code, decimal Quantity, DateOnly? Expiration = null, DateOnly? Manufacturing = null);

public static class Lots
{
    /// <summary>How many lots a line takes</summary>
    public const int Max = 500;

    /// <summary>
    /// Reads the lots of a line: 422 on path for one that is not well formed. A blank quantity
    /// is 1 (a serial number). Repeated codes are added together.
    /// </summary>
    public static List<LotQty> Of(IReadOnlyList<LotInput?>? list, string path)
    {
        var lots = new List<LotQty>();
        if (list is null)
        {
            return lots;
        }
        if (list.Count > Max)
        {
            throw Problem.Invalid(path, $"No máximo {Max} lotes ou séries por item.").ToException();
        }
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var at = $"{path}[{i}]";
            var each = list[i];
            var code = each?.Code?.Trim() ?? "";
            if (code.Length == 0)
            {
                throw Problem.Invalid(at + ".code", "Informe o lote ou o número de série.").ToException();
            }
            if (code.EnumerateRunes().Count() > 60)
            {
                throw Problem.Invalid(at + ".code", "O lote ou a série tem no máximo 60 caracteres.").ToException();
            }
            var quantity = 1m;
            if (each!.Quantity is { } q)
            {
                if (q <= 0)
                {
                    throw Problem.Invalid(at + ".quantity", "A quantidade deve ser maior que zero.").ToException();
                }
                quantity = StockService.Scale(q, 4);
            }
            var (exp, man) = (Date(each.ExpirationDate, at + ".expirationDate"), Date(each.ManufacturingDate, at + ".manufacturingDate"));
            if (exp is { } e && man is { } m && e < m)
            {
                throw Problem.Invalid(at + ".expirationDate", "A validade deve ser depois da fabricação.").ToException();
            }
            if (index.TryGetValue(code, out var j))
            {
                var seen = lots[j];
                lots[j] = seen with
                {
                    Quantity = seen.Quantity + quantity, Expiration = seen.Expiration ?? exp, Manufacturing = seen.Manufacturing ?? man,
                };
                continue;
            }
            index[code] = lots.Count;
            lots.Add(new LotQty(code, quantity, exp, man));
        }
        return lots;
    }

    private static DateOnly? Date(string? text, string path)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw Problem.Invalid(path, "Informe uma data (aaaa-mm-dd).").ToException();
    }

    private static DateOnly? DateOrNull(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>The lots kept in an item (jsonb), as given or as Of read them</summary>
    public static List<LotInput?> Inputs(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<LotInput?>>(json, JsonConventions.Options) ?? [];

    /// <summary>The lots of the body kept as they came, until the document checks them</summary>
    public static string Raw(IReadOnlyList<LotInput?>? list) => JsonSerializer.Serialize(list ?? [], JsonConventions.Options);

    /// <summary>The lots kept in an item, read (what Json wrote is always well formed)</summary>
    public static List<LotQty> Stored(string? json) => Of(Inputs(json), "lots");

    /// <summary>The JSON kept in the item: the lots as Of read them</summary>
    public static string Json(IEnumerable<LotQty> lots) => JsonSerializer.Serialize(Views(lots), JsonConventions.Options);

    public static List<LotView> Views(IEnumerable<LotQty> lots) =>
        lots.Select(l => new LotView(l.Code, l.Quantity, l.Expiration, l.Manufacturing)).ToList();

    /// <summary>The lots of an item as the answers have them (those without a code, of a body not checked yet, left out)</summary>
    public static List<LotView> Views(string? json) => Inputs(json).Where(l => !string.IsNullOrWhiteSpace(l?.Code))
        .Select(l => new LotView(l!.Code!.Trim(), StockService.Scale(l.Quantity ?? 1, 4), DateOrNull(l.ExpirationDate),
            DateOrNull(l.ManufacturingDate))).ToList();

    public static decimal Sum(IEnumerable<LotQty> lots) => lots.Sum(l => l.Quantity);

    /// <summary>
    /// 422 on path unless the lots fit the product and the quantity: none for a product without
    /// tracking; for a tracked one, lots that add to the quantity (when required or given), whole
    /// units for a serial number
    /// </summary>
    public static void Check(StockProduct product, decimal quantity, IReadOnlyList<LotQty> lots, bool required, string path)
    {
        if (!product.Tracked)
        {
            if (lots.Count > 0)
            {
                throw Problem.Invalid(path, product.Sku + " não é rastreado por lote ou série.").ToException();
            }
            return;
        }
        if (lots.Count == 0)
        {
            if (required)
            {
                throw Problem.Invalid(path, $"{product.Sku} é rastreado: informe {Noun(product.Tracking, true)}.").ToException();
            }
            return;
        }
        if (product.Tracking == Tracking.Serial)
        {
            for (var i = 0; i < lots.Count; i++)
            {
                if (lots[i].Quantity != 1)
                {
                    throw Problem.Invalid($"{path}[{i}].quantity", "Cada número de série é uma unidade.").ToException();
                }
            }
        }
        var total = Sum(lots);
        if (StockService.Scale(total, 4) != StockService.Scale(quantity, 4))
        {
            throw Problem.Invalid(path, $"{product.Sku}: {Noun(product.Tracking, true)} somam {Ledger.Plain(total)}, a quantidade do item é "
                + $"{Ledger.Plain(StockService.Scale(quantity, 4))}.").ToException();
        }
    }

    public static string Noun(string tracking, bool plural) => (tracking, plural) switch
    {
        (Tracking.Serial, true) => "os números de série",
        (Tracking.Serial, false) => "o número de série",
        (_, true) => "os lotes",
        _ => "o lote",
    };

    /// <summary>"a série" or "o lote"</summary>
    public static string One(string tracking) => tracking == Tracking.Serial ? "a série" : "o lote";
}
