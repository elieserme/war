using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    // Diagnostic listeners are process-wide. Count only this fixture's database and exclude
    // SaveChanges batches, which legitimately grow with the number of persisted rows.
    private sealed class SqlCounter(string database) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> subscriptions = [];
        public int Count;
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.EntityFrameworkCore") subscriptions.Add(listener.Subscribe(this));
        }
        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Key == RelationalEventId.CommandExecuted.Name &&
                entry.Value is CommandExecutedEventData command &&
                command.Connection.Database == database && command.CommandSource != CommandSource.SaveChanges)
                Interlocked.Increment(ref Count);
        }
        public void OnError(Exception error) { }
        public void OnCompleted() { }
        public void Dispose()
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
        }
    }

    private async Task<(JsonElement Result, int Count)> MeasureQueries(string operation, int rows, int limit,
        Func<Task<JsonElement>> request)
    {
        using var counter = new SqlCounter(new NpgsqlConnectionStringBuilder(db.Connection).Database!);
        using var subscription = DiagnosticListener.AllListeners.Subscribe(counter);
        var result = await request();
        var count = counter.Count;
        Console.WriteLine($"BUDGET {operation} {rows} rows {count} SQL");
        Assert.InRange(count, 1, limit);
        return (result, count);
    }

    [Fact]
    public async Task StockQueryBudgetForFiveHundredMovements()
    {
        using var c = await Shop("870099880001");
        var (warehouseId, productId) = await StockItem(c);
        int? baseline = null;
        foreach (var n in new[] { 1, 500 })
        {
            var items = Enumerable.Repeat(new { productId, quantity = 1, unitCost = 2 }, n);
            var (result, count) = await MeasureQueries("adjustment", n, 40,
                () => Call(c, "../stock/adjustments", new { warehouseId, reason = "initial", items }, 201));
            baseline ??= count;
            Assert.True(count <= baseline + 2, $"Adjustment issued {count} commands, baseline {baseline}.");
            Assert.Equal(n, result.GetProperty("movements").GetArrayLength());
        }
        Assert.Equal("501.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
    }

    [Fact]
    public async Task StockQueryBudgetForOneThousandSerialsAndPagedBalances()
    {
        using var c = await Shop("870099880002");
        var (warehouse, product) = await StockItem(c, "serial");
        var lots = Enumerable.Range(0, 1000).Select(i => (object)new { code = $"S{i:D4}", quantity = 1 }).ToArray();
        await MeasureQueries("receive", lots.Length, 40, () => Adjust(c, warehouse, product, lots.Length, 2, lots: lots));
        var (page, _) = await MeasureQueries("lots", 10, 30,
            () => Call(c, $"../stock/lots?productId={product}&inStock=true&size=10&page=99"));
        Assert.Equal(10, page.GetArrayLength());
        Assert.Equal("S0990", Value(page[0], "code"));
        var (result, _) = await MeasureQueries("consume", lots.Length, 40,
            () => Adjust(c, warehouse, product, -lots.Length, lots: lots));
        Assert.Equal(lots.Length, result.GetProperty("movements")[0].GetProperty("lots").GetArrayLength());
        Assert.Equal("0.0000", Value(await Balance(c, warehouse, product), "quantity"));
    }
}
