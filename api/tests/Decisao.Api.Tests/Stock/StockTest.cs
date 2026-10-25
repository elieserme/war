using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Stock;

// Warehouses, balances, movements, adjustments, transfers and inventory counts (04 §6, §11.2)
public sealed class StockTest(ApiFactory factory) : ApiTest(factory)
{
    [Fact]
    public async Task TheSignupSeedsTheHeadOfficeAndItsWarehouse()
    {
        var owner = await Api.Signup("Loja A");
        Assert.Equal(["MATRIZ"], (await Api.Get("/v1/stores", owner)).Expect(200).All("name"));
        var warehouses = (await Api.Get("/v1/warehouses", owner)).Expect(200);
        Assert.Equal(["D01"], warehouses.All("code"));
        Assert.Equal("True", warehouses.S("[0].isDefault"));
    }

    [Fact]
    public async Task ANewStoreGetsItsDefaultWarehouse()
    {
        var owner = await Api.Signup("Loja A");
        var store = await Create(owner, "/v1/stores", new { name = "Filial" });
        var warehouses = (await Api.Get("/v1/warehouses?storeId=" + store, owner)).Expect(200);
        Assert.Equal(["D02"], warehouses.All("code"));
        Assert.Equal("True", warehouses.S("[0].isDefault"));
        var warehouse = warehouses.S("[0].id");
        // The default is changed by setting another one, and is not deleted
        var other = await Create(owner, "/v1/warehouses", new { storeId = store, code = "d03", name = "Fundos", isDefault = true });
        Assert.Equal("False", (await Api.Get("/v1/warehouses/" + warehouse, owner)).Expect(200).S("isDefault"));
        var created = (await Api.Get("/v1/warehouses/" + other, owner)).Expect(200);
        Assert.Equal("D03", created.S("code"));
        Assert.Equal("True", created.S("isDefault"));
        (await Api.Delete("/v1/warehouses/" + other, owner)).Problem(409, "default_warehouse");
        // A warehouse with stock is not deleted
        var product = await Product(owner, "P1");
        await Adjust(owner, warehouse!, "initial", new { productId = product, quantity = "2" });
        (await Api.Delete("/v1/warehouses/" + warehouse, owner)).Problem(409, "warehouse_not_empty");
    }

    [Fact]
    public async Task EntriesKeepTheWeightedAverageCost()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var product = await Product(owner, "P1");
        await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "10", unitCost = "4" });
        await Adjust(owner, warehouse, "adjustment", new { productId = product, direction = "in", quantity = "30", unitCost = "8" });
        // (10 × 4 + 30 × 8) / 40 = 7
        var balance = (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200);
        Assert.Equal("40.0000", balance.S("[0].quantity"));
        Assert.Equal("7.0000", balance.S("[0].averageCost"));
        Assert.Equal("7.0000", (await Api.Get("/v1/products/" + product, owner)).Expect(200).S("averageCost"));
        // Exits take the average cost and keep it
        await Adjust(owner, warehouse, "loss", new { productId = product, quantity = "5" });
        var reply = await Api.Get($"/v1/products/{product}/movements", owner);
        var movements = reply.Expect(200);
        Assert.Equal("3", reply.Header("X-Total-Count"));
        Assert.Equal("loss", movements.S("[0].reason"));
        Assert.Equal("out", movements.S("[0].direction"));
        Assert.Equal("7.0000", movements.S("[0].unitCost"));
        Assert.Equal("35.00", movements.S("[0].totalCost"));
        Assert.Equal("35.0000", movements.S("[0].balanceAfter"));
        Assert.Equal("7.0000", movements.S("[0].averageCostAfter"));
        // newQuantity moves the difference
        await Adjust(owner, warehouse, "adjustment", new { productId = product, newQuantity = "32" });
        var stock = (await Api.Get($"/v1/products/{product}/stock", owner)).Expect(200);
        Assert.Equal("32.0000", stock.S("[0].quantity"));
        Assert.Equal("32.0000", stock.S("[0].available"));
    }

    [Fact]
    public async Task AnExitNeedsStock()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var product = await Product(owner, "P1");
        await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "2" });
        var error = (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse,
            reason = "loss",
            items = new[] { new { productId = product, quantity = "3" } }
        }, owner)).Problem(409, "insufficient_stock");
        Assert.NotNull(error["errors"]!["items[0]"]);
        // loss only goes out
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse,
            reason = "loss",
            items = new[] { new { productId = product, direction = "in", quantity = "1" } }
        }, owner)).Expect(422);
        Assert.Equal("2.0000", (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("[0].quantity"));
    }

    [Fact]
    public async Task ConcurrentExitsNeverTakeTheBalanceBelowZero()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var product = await Product(owner, "P1");
        await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "10" });
        var statuses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(async () => (await Api.Post("/v1/stock/adjustments",
            new { warehouseId = warehouse, reason = "internal_use", items = new[] { new { productId = product, quantity = "1" } } }, owner)).Code)));
        Assert.Equal(10, statuses.Count(s => s == 201));
        Assert.Equal(10, statuses.Count(s => s == 409));
        Assert.Equal("0.0000", (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("[0].quantity"));
    }

    [Fact]
    public async Task AManualMovementIsReversedOnce()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var product = await Product(owner, "P1");
        var adjustment = await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "4", unitCost = "2" });
        Assert.Single(adjustment["movements"]!.AsArray());
        var movement = adjustment.S("movements[0].id");
        var reversal = (await Api.Post($"/v1/stock/movements/{movement}/reverse", null, owner)).Expect(200);
        Assert.Equal("reversal", reversal.S("reason"));
        Assert.Equal("out", reversal.S("direction"));
        Assert.Equal(movement, reversal.S("reversalOf"));
        (await Api.Post($"/v1/stock/movements/{movement}/reverse", null, owner)).Problem(409, "already_reversed");
        Assert.Equal("0.0000", (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("[0].quantity"));
    }

    [Fact]
    public async Task LowStockComparesToTheMinimum()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var low = await Product(owner, "P1");
        var ok = await Product(owner, "P2");
        await Adjust(owner, warehouse, "initial", new { productId = low, quantity = "2" });
        await Adjust(owner, warehouse, "initial", new { productId = ok, quantity = "5" });
        Assert.Equal([low], (await Api.Get("/v1/products?lowStock=true", owner)).Expect(200).All("id"));
        Assert.Equal([low], (await Api.Get("/v1/stock/balances?belowMin=true", owner)).Expect(200).All("productId"));
        Assert.Equal([ok], (await Api.Get("/v1/stock/balances?q=p2", owner)).Expect(200).All("productId"));
    }

    [Fact]
    public async Task TheCostOfTheStockIsOnlyForWhoMaySeeIt()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var warehouse = await DefaultWarehouse(owner);
        var product = await Product(owner, "P1");
        await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "2", unitCost = "3" });
        var balances = (await Api.Get("/v1/stock/balances", seller)).Expect(200);
        Assert.Equal("2.0000", balances.S("[0].quantity"));
        Assert.Null(balances.S("[0].averageCost"));
        Assert.Null((await Api.Get("/v1/stock/movements", seller)).Expect(200).S("[0].unitCost"));
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse,
            reason = "initial",
            items = new[] { new { productId = product, quantity = "1" } }
        }, seller)).Expect(403);
    }

    [Fact]
    public async Task ATransferMovesTheStockAtTheOriginCost()
    {
        var owner = await Api.Signup("Loja A");
        var from = await DefaultWarehouse(owner);
        var store = (await Api.Get("/v1/stores", owner)).Expect(200).S("[0].id");
        var to = await Create(owner, "/v1/warehouses", new { storeId = store, code = "D02", name = "Vitrine" });
        var product = await Product(owner, "P1");
        await Adjust(owner, from, "initial", new { productId = product, quantity = "10", unitCost = "6" });
        var transfer = await Create(owner, "/v1/stock/transfers", new
        {
            fromWarehouseId = from,
            toWarehouseId = to,
            items = new[] { new { productId = product, quantity = "4" } }
        });
        var draft = (await Api.Get("/v1/stock/transfers/" + transfer, owner)).Expect(200);
        Assert.Equal("TRF-000001", draft.S("code"));
        Assert.Equal("draft", draft.S("status"));
        var done = (await Api.Post($"/v1/stock/transfers/{transfer}/complete", null, owner)).Expect(200);
        Assert.Equal("completed", done.S("status"));
        Assert.NotNull(done.S("completedAt"));
        var target = (await Api.Get($"/v1/stock/balances?productId={product}&warehouseId={to}", owner)).Expect(200);
        Assert.Equal("4.0000", target.S("[0].quantity"));
        Assert.Equal("6.0000", target.S("[0].averageCost"));
        Assert.Equal("6.0000", (await Api.Get($"/v1/stock/balances?productId={product}&warehouseId={from}", owner)).Expect(200).S("[0].quantity"));
        Assert.Equivalent(new[] { "transfer_out", "transfer_in" }, (await Api.Get("/v1/stock/movements?sourceId=" + transfer, owner)).Expect(200).All("reason"));
        // Done is done
        (await Api.Post($"/v1/stock/transfers/{transfer}/cancel", null, owner)).Problem(409, "invalid_status");
        (await Api.Delete("/v1/stock/transfers/" + transfer, owner)).Expect(409);
        (await Api.Post("/v1/stock/transfers", new
        {
            fromWarehouseId = from,
            toWarehouseId = from,
            items = new[] { new { productId = product, quantity = "1" } }
        }, owner)).Expect(422);
    }

    [Fact]
    public async Task AnInventoryCountAdjustsTheDifferences()
    {
        var owner = await Api.Signup("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var more = await Product(owner, "P1");
        var less = await Product(owner, "P2");
        var same = await Product(owner, "P3");
        foreach (var product in new[] { more, less, same })
        {
            await Adjust(owner, warehouse, "initial", new { productId = product, quantity = "5" });
        }
        var count = await Create(owner, "/v1/inventory-counts", new { warehouseId = warehouse, scope = "full" });
        var started = (await Api.Post($"/v1/inventory-counts/{count}/start", null, owner)).Expect(200);
        Assert.Equal("counting", started.S("status"));
        Assert.Equal(3, started["items"]!.AsArray().Count);
        Assert.Equal("5.0000", started["items"].Find("productId", more).S("expectedQuantity"));
        var counted = (await Api.Put($"/v1/inventory-counts/{count}/items", new
        {
            items = new[]
            {
                new { productId = more, countedQuantity = "7" }, new { productId = less, countedQuantity = "1" },
                new { productId = same, countedQuantity = "5" },
            },
        }, owner)).Expect(200);
        Assert.Equal("-4.0000", counted["items"].Find("productId", less).S("difference"));
        Assert.NotNull(counted["items"].Find("productId", less).S("countedBy"));
        Assert.Equal("closed", (await Api.Post($"/v1/inventory-counts/{count}/close", null, owner)).Expect(200).S("status"));
        Assert.Equal("7.0000", (await Api.Get("/v1/stock/balances?productId=" + more, owner)).Expect(200).S("[0].quantity"));
        Assert.Equal("1.0000", (await Api.Get("/v1/stock/balances?productId=" + less, owner)).Expect(200).S("[0].quantity"));
        Assert.Equal(["inventory", "inventory"], (await Api.Get("/v1/stock/movements?sourceId=" + count, owner)).Expect(200).All("reason"));
        (await Api.Post($"/v1/inventory-counts/{count}/cancel", null, owner)).Expect(409);
    }
}
