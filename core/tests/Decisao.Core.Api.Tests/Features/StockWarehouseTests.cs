using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class TrackingTests
{
    [Fact]
    public async Task TwoWarehousesCannotReceiveTheSameSerialEvenAfterReversal()
    {
        var owner = await Api.SignUp("Loja");
        var first = await DefaultWarehouse(owner);
        var second = await Api.Create(owner, "/v1/warehouses", new { storeId = await Store(owner), code = "D02", name = "Vitrine" });
        var productId = await Product(owner, "SER", "serial");
        Task<Reply> Receive(string warehouseId) => Api.Post("/v1/stock/adjustments", new
        {
            warehouseId, reason = "initial",
            items = new[] { new { productId, quantity = "1", unitCost = "10", lots = new[] { new { code = "SN1" } } } },
        }, owner);

        // The second round reuses the lot row, so a unique constraint alone cannot stop a double entry.
        for (var round = 0; round < 2; round++)
        {
            var attempts = await Task.WhenAll(Receive(first), Receive(second));
            var posted = Assert.Single(attempts, reply => reply.Status == 201).Expect(201);
            Assert.Single(attempts, reply => reply.Status == 422).Invalid("items[0].lots[0].code");
            Assert.Equal("1.0000", (await LotOf(owner, productId, "SN1")).S("quantity"));
            var history = (await Api.Get($"/v1/products/{productId}/movements", owner)).Expect(200);
            Assert.Equal(2 * round + 1, history.AsArray().Count);

            (await Action("/v1/stock/movements/" + posted.S("movements.0.id") + "/reverse", owner)).Expect(200);
            Assert.Equal("0.0000", (await LotOf(owner, productId, "SN1")).S("quantity"));
        }
    }

    [Fact]
    public async Task AFormerLotCodeFollowsCurrentSerialTrackingAcrossWarehouses()
    {
        var owner = await Api.SignUp("Loja");
        var first = await DefaultWarehouse(owner);
        var second = await Api.Create(owner, "/v1/warehouses", new { storeId = await Store(owner), code = "D02", name = "Vitrine" });
        var productId = await Product(owner, "LOT", "lot");
        Task<Reply> Receive(string warehouseId) => Api.Post("/v1/stock/adjustments", new
        {
            warehouseId, reason = "initial",
            items = new[] { new { productId, quantity = "1", unitCost = "10", lots = new[] { new { code = "S1", quantity = "1" } } } },
        }, owner);

        var entry = (await Receive(first)).Expect(201);
        (await Action("/v1/stock/movements/" + entry.S("movements.0.id") + "/reverse", owner)).Expect(200);
        var product = (await Api.Get("/v1/products/" + productId, owner)).Expect(200).AsObject();
        product["tracking"] = "serial";
        product["allowFraction"] = false;
        (await Api.Put("/v1/products/" + productId, product, owner)).Expect(204);

        (await Receive(first)).Expect(201);
        (await Receive(second)).Invalid("items[0].lots[0].code");
        Assert.Equal("1.0000", (await LotOf(owner, productId, "S1")).S("quantity"));
    }

    [Fact]
    public async Task ProductHistoryContainsTheWeightedCostAcrossWarehousesOnlyWhenChanged()
    {
        var owner = await Api.SignUp("Loja");
        var first = await DefaultWarehouse(owner);
        var second = await Api.Create(owner, "/v1/warehouses", new { storeId = await Store(owner), code = "D02", name = "Vitrine" });
        var productId = await Product(owner, "MED", "none");
        async Task Receive(string warehouseId, string quantity, string unitCost)
        {
            (await Api.Post("/v1/stock/adjustments", new
            {
                warehouseId, reason = "initial", items = new[] { new { productId, quantity, unitCost } },
            }, owner)).Expect(201);
        }

        await Receive(first, "1", "4");
        await Receive(second, "3", "8");
        await Receive(first, "1", "7");
        var history = (await Api.Get($"/v1/products/{productId}/revisions", owner)).Expect(200);
        Assert.Equal(["create", "update", "update"], history.All("type"));
        Assert.Equal("4.0000", history.S("1.data.averageCost"));
        Assert.Equal("7.0000", history.S("2.data.averageCost"));
        Assert.Equal("MED", history.S("2.data.sku"));
        Assert.Equal("20.00", history.S("2.data.salePrice"));
        Assert.Equal("7.0000", (await Api.Get($"/v1/products/{productId}", owner)).Expect(200).S("averageCost"));
    }
}
