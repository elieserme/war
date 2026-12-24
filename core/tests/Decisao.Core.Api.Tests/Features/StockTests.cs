using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Warehouses, balances, movements, adjustments, transfers and inventory counts (04 §6, §11.2)</summary>
[Collection("api")]
public sealed partial class StockTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> Product(Session o, string sku) => await Api.Create(o, "/v1/products", new
    {
        sku, name = "Produto " + sku, unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id"),
        salePrice = "20", costPrice = "5", minStock = "3",
    });

    private async Task<string> DefaultWarehouse(Session o)
    {
        var warehouses = (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200);
        Assert.Single(warehouses.AsArray());
        return warehouses[0].S("id");
    }

    private async Task<JsonNode> Adjust(Session o, string warehouse, string reason, object item) =>
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason, items = new[] { item } }, o)).Expect(201);

    private async Task<JsonNode> Balance(Session o, string query) => (await Api.Get("/v1/stock/balances?" + query, o)).Expect(200);

    private Task<Reply> Action(string path, Session o) => Api.Post(path, new RawJson("null"), o);

    private static JsonNode Find(JsonNode? list, string field, string value) => list!.AsArray().First(i => i.S(field) == value)!;

    [Fact]
    public async Task ConcurrentSingleProductEntriesKeepFirstAndExistingBalances()
    {
        var owner = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(owner);
        var productId = await Product(owner, "A");
        Task<JsonNode> Enter() => Adjust(owner, warehouse, "adjustment",
            new { productId, direction = "in", quantity = "2", unitCost = "4" });

        await Task.WhenAll(Enter(), Enter());
        await Task.WhenAll(Enter(), Enter());

        var balance = Assert.Single((await Balance(owner, "productId=" + productId)).AsArray());
        Assert.Equal("8.0000", balance.S("quantity"));
        var movements = (await Api.Get($"/v1/products/{productId}/movements", owner)).Expect(200);
        Assert.Equal(4, movements.AsArray().Count);
    }

    [Fact]
    public async Task ConcurrentFirstEntriesShareBalancesInReverseProductOrder()
    {
        var owner = await Api.SignUp("Loja A");
        var warehouseId = await DefaultWarehouse(owner);
        var a = await Product(owner, "A");
        var b = await Product(owner, "B");
        Task<Reply> Enter(params string[] products) => Api.Post("/v1/stock/adjustments", new
        {
            warehouseId, reason = "adjustment",
            items = products.Select(productId => new { productId, direction = "in", quantity = "2", unitCost = "4" }),
        }, owner);

        var replies = await Task.WhenAll(Enter(a, b), Enter(b, a));
        foreach (var reply in replies) reply.Expect(201);
        foreach (var product in new[] { a, b })
        {
            var balances = await Balance(owner, "productId=" + product);
            Assert.Single(balances.AsArray());
            Assert.Equal("4.0000", balances[0].S("quantity"));
            var movements = (await Api.Get($"/v1/products/{product}/movements", owner)).Expect(200);
            Assert.Equal(2, movements.AsArray().Count);
        }
    }

    [Fact]
    public async Task ANewStoreGetsItsDefaultWarehouse()
    {
        var o = await Api.SignUp("Loja A");
        var store = await Api.Create(o, "/v1/stores", new { name = "Filial" });
        var warehouses = (await Api.Get("/v1/warehouses?storeId=" + store, o)).Expect(200);
        Assert.Equal(["D02"], warehouses.All("code"));
        Assert.Equal("true", warehouses[0].S("isDefault"));
        var warehouse = warehouses[0].S("id");
        var other = await Api.Create(o, "/v1/warehouses", new { storeId = store, code = "d03", name = "Fundos", isDefault = true });
        Assert.Equal("false", (await Api.Get("/v1/warehouses/" + warehouse, o)).Expect(200).S("isDefault"));
        var created = (await Api.Get("/v1/warehouses/" + other, o)).Expect(200);
        Assert.Equal("D03", created.S("code"));
        Assert.Equal("true", created.S("isDefault"));
        (await Api.Delete("/v1/warehouses/" + other, o)).Problem(409, "default_warehouse");
        var p = await Product(o, "P1");
        await Adjust(o, warehouse, "initial", new { productId = p, quantity = "2" });
        (await Api.Delete("/v1/warehouses/" + warehouse, o)).Problem(409, "warehouse_not_empty");
    }

    [Fact]
    public async Task EntriesKeepTheWeightedAverageCost()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "P1");
        await Adjust(o, warehouse, "initial", new { productId = p, quantity = "10", unitCost = "4" });
        await Adjust(o, warehouse, "adjustment", new { productId = p, direction = "in", quantity = "30", unitCost = "8" });
        // (10 × 4 + 30 × 8) / 40 = 7
        var balances = await Balance(o, "productId=" + p);
        Assert.Equal("40.0000", balances[0].S("quantity"));
        Assert.Equal("7.0000", balances[0].S("averageCost"));
        Assert.Equal("7.0000", (await Api.Get("/v1/products/" + p, o)).Expect(200).S("averageCost"));
        // Exits take the average cost and keep it
        await Adjust(o, warehouse, "loss", new { productId = p, quantity = "5" });
        var reply = await Api.Get($"/v1/products/{p}/movements", o);
        Assert.Equal("3", reply.Header("X-Total-Count"));
        var movements = reply.Expect(200);
        Assert.Equal("loss", movements[0].S("reason"));
        Assert.Equal("out", movements[0].S("direction"));
        Assert.Equal("7.0000", movements[0].S("unitCost"));
        Assert.Equal("35.00", movements[0].S("totalCost"));
        Assert.Equal("35.0000", movements[0].S("balanceAfter"));
        Assert.Equal("7.0000", movements[0].S("averageCostAfter"));
        Assert.Equal("P1", movements[0].S("sku"));
        // newQuantity moves the difference
        await Adjust(o, warehouse, "adjustment", new { productId = p, newQuantity = "32" });
        var stock = (await Api.Get($"/v1/products/{p}/stock", o)).Expect(200);
        Assert.Equal("32.0000", stock[0].S("quantity"));
        Assert.Equal("32.0000", stock[0].S("available"));
        Assert.Equal("D01", stock[0].S("warehouseCode"));
        // The averageCost of the product is in its history
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/products/{p}/revisions", o)).Expect(200).All("type").Take(2));
        (await Api.Get($"/v1/products/{Values.UuidV7()}/stock", o)).Problem(404, "not_found");
        (await Api.Get("/v1/stock/movements?dateFrom=ontem", o)).Problem(400, "bad_request");
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        Assert.Equal(4, (await Api.Get($"/v1/stock/movements?productId={p}&dateFrom=2020-01-01&dateTo={today}", o)).Expect(200).AsArray().Count);
    }

    [Fact]
    public async Task AnExitNeedsStock()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "P1");
        await Adjust(o, warehouse, "initial", new { productId = p, quantity = "2" });
        var problem = (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "loss",
            items = new[] { new { productId = p, quantity = "3" } } }, o)).Problem(409, "insufficient_stock");
        Assert.Equal(["P1: disponível 2, necessário 3."], problem["errors"]!["items[0]"]!.AsArray().Select(m => (string)m!).ToList());
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "loss",
            items = new[] { new { productId = p, direction = "in", quantity = "1" } } }, o)).Invalid("items[0].direction");
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "adjustment",
            items = new[] { new { productId = p } } }, o)).Invalid("items[0]");
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "sale", items = Array.Empty<object>() }, o)).Expect(422);
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = Values.UuidV7(), reason = "initial",
            items = new[] { new { productId = p, quantity = "1" } } }, o)).Invalid("warehouseId");
        Assert.Equal("2.0000", (await Balance(o, "productId=" + p))[0].S("quantity"));
    }

    [Fact]
    public async Task ConcurrentExitsNeverTakeTheBalanceBelowZero()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "P1");
        await Adjust(o, warehouse, "initial", new { productId = p, quantity = "10" });
        var body = new { warehouseId = warehouse, reason = "internal_use", items = new[] { new { productId = p, quantity = "1" } } };
        var replies = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Api.Post("/v1/stock/adjustments", body, o)));
        Assert.Equal(10, replies.Count(r => r.Status == 201));
        Assert.Equal(10, replies.Count(r => r.Status == 409));
        Assert.Equal("0.0000", (await Balance(o, "productId=" + p))[0].S("quantity"));
    }

    [Fact]
    public async Task AManualMovementIsReversedOnce()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "P1");
        var adjustment = await Adjust(o, warehouse, "initial", new { productId = p, quantity = "4", unitCost = "2" });
        Assert.Single(adjustment["movements"]!.AsArray());
        Assert.Equal(adjustment.S("id"), adjustment["movements"]![0].S("sourceId"));
        var movement = adjustment["movements"]![0].S("id");
        var reversal = (await Action($"/v1/stock/movements/{movement}/reverse", o)).Expect(200);
        Assert.Equal("reversal", reversal.S("reason"));
        Assert.Equal("out", reversal.S("direction"));
        Assert.Equal(movement, reversal.S("reversalOf"));
        (await Action($"/v1/stock/movements/{movement}/reverse", o)).Problem(409, "already_reversed");
        (await Action($"/v1/stock/movements/{reversal.S("id")}/reverse", o)).Problem(409, "not_reversible");
        (await Action($"/v1/stock/movements/{Values.UuidV7()}/reverse", o)).Problem(404, "not_found");
        Assert.Equal("0.0000", (await Balance(o, "productId=" + p))[0].S("quantity"));
    }

    [Fact]
    public async Task LowStockComparesToTheMinimum()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        string low = await Product(o, "P1"), ok = await Product(o, "P2"), none = await Product(o, "P3");
        await Adjust(o, warehouse, "initial", new { productId = low, quantity = "2" });
        await Adjust(o, warehouse, "initial", new { productId = ok, quantity = "5" });
        var lows = (await Api.Get("/v1/products?lowStock=true", o)).Expect(200).All("id").Order().ToList();
        Assert.Equal(new[] { low, none }.Order().ToList(), lows);
        var store = (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");
        var other = await Api.Create(o, "/v1/stores", new { name = "Filial" });
        Assert.Equal(2, (await Api.Get("/v1/products?lowStock=true&storeId=" + store, o)).Expect(200).AsArray().Count);
        Assert.Equal(3, (await Api.Get("/v1/products?lowStock=true&storeId=" + other, o)).Expect(200).AsArray().Count);
        Assert.Equal([low], (await Balance(o, "belowMin=true")).All("productId"));
        Assert.Equal([ok], (await Balance(o, "q=p2")).All("productId"));
        Assert.Empty((await Balance(o, "storeId=" + other)).AsArray());
    }

    [Fact]
    public async Task TheCostOfTheStockIsOnlyForWhoMaySeeIt()
    {
        var o = await Api.SignUp("Loja A");
        var sl = await Api.Member(o, "seller");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "P1");
        await Adjust(o, warehouse, "initial", new { productId = p, quantity = "2", unitCost = "3" });
        var balances = (await Api.Get("/v1/stock/balances", sl)).Expect(200);
        Assert.Equal("2.0000", balances[0].S("quantity"));
        Assert.Null(balances[0]!["averageCost"]);
        var movements = (await Api.Get("/v1/stock/movements", sl)).Expect(200);
        Assert.Null(movements[0]!["unitCost"]);
        Assert.Null(movements[0]!["totalCost"]);
        (await Api.Post("/v1/stock/adjustments", new { warehouseId = warehouse, reason = "initial",
            items = new[] { new { productId = p, quantity = "1" } } }, sl)).Expect(403);
        (await Api.Get("/v1/stock/transfers", sl)).Expect(403);
        (await Api.Get("/v1/inventory-counts", sl)).Expect(403);
    }

    [Fact]
    public async Task ATransferMovesTheStockAtTheOriginCost()
    {
        var o = await Api.SignUp("Loja A");
        var from = await DefaultWarehouse(o);
        var store = (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");
        var to = await Api.Create(o, "/v1/warehouses", new { storeId = store, code = "D02", name = "Vitrine" });
        var p = await Product(o, "P1");
        await Adjust(o, from, "initial", new { productId = p, quantity = "10", unitCost = "6" });
        var transfer = await Api.Create(o, "/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = to,
            items = new[] { new { productId = p, quantity = "4" } } });
        var draft = (await Api.Get("/v1/stock/transfers/" + transfer, o)).Expect(200).AsObject();
        Assert.Equal("TRF-000001", draft.S("code"));
        Assert.Equal("draft", draft.S("status"));
        Assert.Equal("4.0000", draft["items"]![0].S("quantity"));
        // The API keeps the number and the status
        draft["status"] = "completed";
        draft["code"] = "X";
        draft["notes"] = "Vitrine nova";
        (await Api.Put("/v1/stock/transfers/" + transfer, draft, o)).Expect(204);
        var kept = (await Api.Get("/v1/stock/transfers/" + transfer, o)).Expect(200);
        Assert.Equal("TRF-000001 draft", kept.S("code") + " " + kept.S("status"));
        var done = (await Action($"/v1/stock/transfers/{transfer}/complete", o)).Expect(200);
        Assert.Equal("completed", done.S("status"));
        Assert.Equal(System.Text.Json.JsonValueKind.String, done["completedAt"]!.GetValueKind());
        var target = await Balance(o, $"productId={p}&warehouseId={to}");
        Assert.Equal("4.0000", target[0].S("quantity"));
        Assert.Equal("6.0000", target[0].S("averageCost"));
        Assert.Equal("6.0000", (await Balance(o, $"productId={p}&warehouseId={from}"))[0].S("quantity"));
        Assert.Equal(["transfer_in", "transfer_out"],
            (await Api.Get("/v1/stock/movements?sourceId=" + transfer, o)).Expect(200).All("reason").Order().ToList());
        (await Action($"/v1/stock/transfers/{transfer}/cancel", o)).Problem(409, "invalid_status");
        (await Action($"/v1/stock/transfers/{transfer}/complete", o)).Problem(409, "invalid_status");
        (await Api.Delete("/v1/stock/transfers/" + transfer, o)).Problem(409, "invalid_status");
        (await Api.Post("/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = from,
            items = new[] { new { productId = p, quantity = "1" } } }, o)).Invalid("toWarehouseId");
        (await Api.Post("/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = to, items = Array.Empty<object>() }, o))
            .Invalid("items");
        (await Api.Post("/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = to,
            items = new[] { new { productId = p, quantity = "1" }, new { productId = p, quantity = "2" } } }, o)).Invalid("items[1].productId");
        // More than the origin has
        var second = await Api.Create(o, "/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = to,
            items = new[] { new { productId = p, quantity = "7" } } });
        Assert.Equal("TRF-000002", (await Api.Get("/v1/stock/transfers/" + second, o)).Expect(200).S("code"));
        (await Action($"/v1/stock/transfers/{second}/complete", o)).Problem(409, "insufficient_stock");
        Assert.Equal("cancelled", (await Action($"/v1/stock/transfers/{second}/cancel", o)).Expect(200).S("status"));
    }

    [Fact]
    public async Task AnInventoryCountAdjustsTheDifferences()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        string more = await Product(o, "P1"), less = await Product(o, "P2"), same = await Product(o, "P3");
        foreach (var p in new[] { more, less, same })
        {
            await Adjust(o, warehouse, "initial", new { productId = p, quantity = "5" });
        }
        var count = await Api.Create(o, "/v1/inventory-counts", new { warehouseId = warehouse, scope = "full" });
        var open = (await Api.Get("/v1/inventory-counts/" + count, o)).Expect(200);
        Assert.Equal("INV-000001 open", open.S("code") + " " + open.S("status"));
        var started = (await Action($"/v1/inventory-counts/{count}/start", o)).Expect(200);
        Assert.Equal("counting", started.S("status"));
        Assert.Equal(3, started["items"]!.AsArray().Count);
        Assert.Equal("5.0000", Find(started["items"], "productId", more).S("expectedQuantity"));
        Assert.Null(Find(started["items"], "productId", more)["difference"]);
        var counted = (await Api.Put($"/v1/inventory-counts/{count}/items", new
        {
            items = new[]
            {
                new { productId = more, countedQuantity = "7" }, new { productId = less, countedQuantity = "1" },
                new { productId = same, countedQuantity = "5" },
            },
        }, o)).Expect(200);
        Assert.Equal("-4.0000", Find(counted["items"], "productId", less).S("difference"));
        Assert.Equal(o.Auth.S("user.id"), Find(counted["items"], "productId", less).S("countedBy"));
        (await Api.Put("/v1/inventory-counts/" + count, new { warehouseId = warehouse }, o)).Problem(409, "invalid_status");
        Assert.Equal("closed", (await Action($"/v1/inventory-counts/{count}/close", o)).Expect(200).S("status"));
        Assert.Equal("7.0000", (await Balance(o, "productId=" + more))[0].S("quantity"));
        Assert.Equal("1.0000", (await Balance(o, "productId=" + less))[0].S("quantity"));
        Assert.Equal(["inventory", "inventory"], (await Api.Get("/v1/stock/movements?sourceId=" + count, o)).Expect(200).All("reason"));
        (await Action($"/v1/inventory-counts/{count}/cancel", o)).Problem(409, "invalid_status");
    }

    [Fact]
    public async Task AnInventoryCountTakesItsProducts()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var parts = await Api.Create(o, "/v1/product-categories", new { name = "Peças" });
        var filters = await Api.Create(o, "/v1/product-categories", new { name = "Filtros", parentId = parts });
        var inside = await Product(o, "P1");
        var body = (await Api.Get("/v1/products/" + inside, o)).Expect(200).AsObject();
        body["categoryId"] = filters;
        (await Api.Put("/v1/products/" + inside, body, o)).Expect(204);
        var outside = await Product(o, "P2");
        (await Api.Post("/v1/inventory-counts", new { warehouseId = warehouse, scope = "category" }, o)).Invalid("categoryId");
        (await Api.Post("/v1/inventory-counts", new { warehouseId = warehouse, scope = "selected" }, o)).Invalid("items");
        (await Api.Post("/v1/inventory-counts", new { warehouseId = warehouse, items = new[] { new { productId = inside } } }, o)).Invalid("items");
        var byCategory = await Api.Create(o, "/v1/inventory-counts", new { warehouseId = warehouse, scope = "category", categoryId = parts });
        var started = (await Action($"/v1/inventory-counts/{byCategory}/start", o)).Expect(200);
        Assert.Equal([inside], started["items"].All("productId"));
        Assert.Equal("0.0000", started["items"]![0].S("expectedQuantity"));
        // A product found on the shelf joins the count
        var counted = (await Api.Put($"/v1/inventory-counts/{byCategory}/items",
            new { items = new[] { new { productId = outside, countedQuantity = "2" } } }, o)).Expect(200);
        Assert.Equal(2, counted["items"]!.AsArray().Count);
        (await Action($"/v1/inventory-counts/{byCategory}/close", o)).Expect(200);
        Assert.Equal("2.0000", (await Balance(o, "productId=" + outside))[0].S("quantity"));
        var selected = await Api.Create(o, "/v1/inventory-counts", new { warehouseId = warehouse, scope = "selected",
            items = new[] { new { productId = outside } } });
        started = (await Action($"/v1/inventory-counts/{selected}/start", o)).Expect(200);
        Assert.Equal("2.0000", started["items"]![0].S("expectedQuantity"));
        (await Api.Put($"/v1/inventory-counts/{selected}/items", new { items = Array.Empty<object>() }, o)).Invalid("items");
        Assert.Equal("cancelled", (await Action($"/v1/inventory-counts/{selected}/cancel", o)).Expect(200).S("status"));
        (await Api.Delete("/v1/inventory-counts/" + selected, o)).Problem(409, "invalid_status");
    }
}
