using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    private static string LotNoun(string tracking, bool plural) => (tracking, plural) switch
    {
        ("serial", true) => "os números de série",
        ("serial", false) => "o número de série",
        (_, true) => "os lotes",
        _ => "o lote"
    };

    private static string NounOf(string tracking) => tracking == "serial" ? "a série" : "o lote";

    public static void CheckLots(ProductStockInfo product, decimal quantity, IReadOnlyList<LotQty> lots, bool required, string path)
    {
        if (!product.IsTracked)
        {
            if (lots.Count > 0)
                throw ProblemException.Invalid(path, $"{product.Sku} não é rastreado por lote ou série.");
            return;
        }
        if (lots.Count == 0)
        {
            if (required)
                throw ProblemException.Invalid(path, $"{product.Sku} é rastreado: informe {LotNoun(product.Tracking, true)}.");
            return;
        }
        if (product.Tracking == "serial")
        {
            for (var i = 0; i < lots.Count; i++)
            {
                if (lots[i].Quantity != 1m)
                    throw ProblemException.Invalid($"{path}[{i}].quantity", "Cada número de série é uma unidade.");
            }
        }
        var sum = lots.Sum(l => l.Quantity);
        if (Scale(sum, 4) != Scale(quantity, 4))
            throw ProblemException.Invalid(path, $"{product.Sku}: {LotNoun(product.Tracking, true)} somam {FormatTrimmed(sum)}, a quantidade do item é {FormatTrimmed(Scale(quantity, 4))}.");
    }

    public static async Task<IReadOnlyDictionary<Guid, ProductStockInfo>> CheckItemLotsAsync(DbWriteTx tx, CrudRecord record, int childIndex, bool required, CancellationToken ct)
    {
        var child = record.Spec.Children[childIndex];
        var rows = record.Children[childIndex];
        var ids = rows.Select(r => r.Get(child, "productId") as Guid?).Where(g => g.HasValue).Select(g => g!.Value).ToArray();
        var products = await LoadProductsAsync(tx, ids, ct);
        CheckItemLots(record, childIndex, required, products);
        return products;
    }

    internal static void CheckItemLots(CrudRecord record, int childIndex, bool required,
        IReadOnlyDictionary<Guid, ProductStockInfo> products)
    {
        var child = record.Spec.Children[childIndex];
        var rows = record.Children[childIndex];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var path = $"{child.JsonName}[{i}].lots";
            var lots = LotsOf(row.Get(child, "lots") as string, path);
            row.Set(child, "lots", LotsJson(lots));

            if (row.Get(child, "productId") is not Guid pid || !products.TryGetValue(pid, out var product))
                continue;
            var qty = (decimal)(row.Get(child, "quantity") ?? 0m);
            CheckLots(product, qty, lots, required, path);
        }
    }

    public static List<LotQty> ItemLots(ChildSpec child, ChildRow row) =>
        LotsOf(row.Get(child, "lots") as string, "lots");
}
