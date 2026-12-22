using System.Diagnostics;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private sealed class SqlCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subscriptions = [];
        public int Count;
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore") subscriptions.Add(listener.Subscribe(this));
        }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Key.EndsWith(".CommandExecuted", StringComparison.Ordinal)) Interlocked.Increment(ref Count);
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
        public void Dispose()
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
        }
    }

    [Fact]
    public async Task SalePricingBatchesLinesAndResolvesGridVariants()
    {
        using var c = await Shop("870012340090");
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var (_, productId) = await StockItem(c);
        var color = await Create(c, "colors", new { name = "Azul", rgb = "#0000ff" });
        var size = await Create(c, "sizes", new { name = "P" });
        var grid = await Call(c, $"../products/{productId}/grid", new { colorIds = new[] { color }, sizeIds = new[] { size } });
        var variantId = Id(grid[0]);
        using var counter = new SqlCounter();
        using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);
        foreach (var n in new[] { 1, 10, 100 })
        {
            counter.Count = 0;
            var items = Enumerable.Range(0, n).Select(i => new { productId, variantId = i % 2 == 0 ? (Guid?)null : variantId, quantity = 1 });
            var result = await Call(c, "../sales-orders/calculate", new { storeId, items });
            Console.WriteLine($"PRICING {n} rows {counter.Count} SQL");
            Assert.InRange(counter.Count, 1, 35);
            var lines = result.GetProperty("items");
            Assert.Equal(n, lines.GetArrayLength());
            Assert.NotEqual(variantId, lines[0].GetProperty("variantId").GetGuid());
            if (n > 1) Assert.Equal(variantId, lines[1].GetProperty("variantId").GetGuid());
        }
    }
}
