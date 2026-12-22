using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    [Fact]
    public async Task SalePricingBatchesLinesAndResolvesGridVariants()
    {
        using var c = await Shop("870012340090");
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var (_, productId) = await StockItem(c);
        var colorIds = new List<Guid>();
        var sizeIds = new List<Guid>();
        for (var i = 0; i < 10; i++)
        {
            colorIds.Add(await Create(c, "colors", new { name = $"Cor {i}" }));
            sizeIds.Add(await Create(c, "sizes", new { name = $"T{i}" }));
        }
        var grid = await Call(c, $"../products/{productId}/grid", new { colorIds, sizeIds });
        var variants = grid.EnumerateArray().Select(Id).ToArray();
        Assert.Equal(100, variants.Length);
        int? baseline = null;
        foreach (var n in new[] { 1, 10, 100, 500 })
        {
            var items = Enumerable.Range(0, n).Select(i => new
            {
                productId, variantId = i % 2 == 0 ? (Guid?)null : variants[(i / 2) % variants.Length], quantity = 1
            }).ToArray();
            var (result, count) = await MeasureQueries("pricing", n, 35,
                () => Call(c, "../sales-orders/calculate", new { storeId, items }));
            baseline ??= count;
            Assert.True(count <= baseline + 2, $"Pricing issued {count} commands for {n} lines, baseline {baseline}.");
            var lines = result.GetProperty("items");
            Assert.Equal(n, lines.GetArrayLength());
            var defaultVariant = lines[0].GetProperty("variantId").GetGuid();
            Assert.DoesNotContain(defaultVariant, variants);
            for (var i = 0; i < n; i++)
                Assert.Equal(items[i].variantId ?? defaultVariant, lines[i].GetProperty("variantId").GetGuid());
        }
    }
}
