using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class StockTests
{
    [Fact]
    public async Task AReservedSerialIsUnavailableUntilItsReservationConsumesIt()
    {
        var owner = await Api.SignUp("Serial");
        var warehouseId = await DefaultWarehouse(owner);
        var unitId = (await Api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var productId = await Api.Create(owner, "/v1/products", new { sku = "SER", name = "Serial", unitId, tracking = "serial" });
        await Adjust(owner, warehouseId, "initial", new { productId, quantity = "2", lots = new[] { new { code = "A" }, new { code = "B" } } });
        const string path = "/v1/stock/reservations";
        var items = new[] { new { productId, quantity = "1", lots = new[] { new { code = "A" } } } };
        var reservation = new { id = Guid.CreateVersion7(), warehouseId, items };
        (await Api.Post(path, reservation, owner)).Expect(201);
        (await Api.Post(path, reservation with { id = Guid.CreateVersion7() }, owner)).Problem(409, "insufficient_stock");
        var input = new { id = Guid.CreateVersion7(), items = new[] { new { productId, quantity = "1", expectedPending = "1" } } };
        (await Api.Post(path + "/" + reservation.id + "/consume", input, owner)).Expect(200);
        var lots = (await Api.Get("/v1/stock/lots?inStock=true&productId=" + productId, owner)).Expect(200);
        Assert.Single(lots.AsArray());
        Assert.Equal("B", lots.S("0.code"));
    }

    [Fact]
    public async Task BlindReviewHidesBalancesAndOnlyApprovalChangesStock()
    {
        var owner = await Api.SignUp("Contagem");
        var warehouseId = await DefaultWarehouse(owner);
        var productId = await Product(owner, "blind");
        await Adjust(owner, warehouseId, "initial", new { productId, quantity = "5" });
        var count = (await Api.Post("/v1/inventory-counts/blind", new { warehouseId, scope = "full" }, owner)).Expect(201);
        var path = "/v1/inventory-counts/" + count.S("id");
        Assert.Null((await Action(path + "/start", owner)).Expect(200)["items"]![0]!["expectedQuantity"]);
        Assert.Null((await Api.Get(path, owner)).Expect(200)["items"]![0]!["expectedQuantity"]);
        var reason = new { notes = "Conferência física" };
        (await Api.Post(path + "/submit", reason, owner)).Problem(409, "incomplete_count");
        var input = new { items = new[] { new { productId, countedQuantity = "4" } } };
        Assert.Null((await Api.Put(path + "/items", input, owner)).Expect(200)["items"]![0]!["difference"]);
        (await Action(path + "/close", owner)).Expect(409);
        Assert.Equal("pending_approval", (await Api.Post(path + "/submit", reason, owner)).Expect(200).S("status"));
        Assert.Null((await Action(path + "/recount", owner)).Expect(200)["items"]![0]!["countedQuantity"]);
        (await Api.Put(path + "/items", input, owner)).Expect(200);
        (await Api.Post(path + "/submit", reason, owner)).Expect(200);
        Assert.Equal("5.0000", (await Balance(owner, "productId=" + productId)).S("0.quantity"));
        Assert.Equal("closed", (await Action(path + "/approve", owner)).Expect(200).S("status"));
        (await Action(path + "/approve", owner)).Expect(409);
        Assert.Equal("4.0000", (await Balance(owner, "productId=" + productId)).S("0.quantity"));
    }

    [Fact]
    public async Task TransitAndReservationsRejectStaleQuantitiesAndReplayOnce()
    {
        var owner = await Api.SignUp("Origem");
        var other = await Api.SignUp("Fora");
        var from = await DefaultWarehouse(owner);
        var store = await Api.Create(owner, "/v1/stores", new { name = "Filial" });
        var to = (await Api.Get("/v1/warehouses?storeId=" + store, owner)).Expect(200).S("0.id");
        var productId = await Product(owner, "transit");
        await Adjust(owner, from, "initial", new { productId, quantity = "10", unitCost = "3" });
        var items = new[] { new { productId, quantity = "4" } };
        var transfer = await Api.Create(owner, "/v1/stock/transfers", new { fromWarehouseId = from, toWarehouseId = to, items });
        var path = "/v1/stock/transfers/" + transfer;
        var draft = (await Api.Get(path, owner)).Expect(200);
        Assert.Equal("0.0000", draft.S("items.0.inTransit"));
        Assert.False(draft["items"]![0]!.AsObject().ContainsKey("dispatchCost"));
        (await Action(path + "/dispatch", other)).Expect(404);
        Assert.Equal("4.0000", (await Action(path + "/dispatch", owner)).Expect(200).S("items.0.inTransit"));
        (await Action(path + "/dispatch", owner)).Expect(200);
        var partial = new { id = Guid.CreateVersion7(), items = new[] { new { productId, quantity = "3", expectedPending = "4" } } };
        foreach (var retry in new[] { 1, 2 })
            Assert.Equal("1.0000", (await Api.Post(path + "/receive", partial, owner)).Expect(200).S("items.0.inTransit"));
        (await Api.Post(path + "/receive", partial with { id = Guid.CreateVersion7() }, owner)).Expect(409);
        var loss = new { id = Guid.CreateVersion7(), notes = "Avaria no transporte",
            items = new[] { new { productId, quantity = "1", expectedPending = "1" } } };
        Assert.Equal("completed", (await Api.Post(path + "/loss", loss, owner)).Expect(200).S("status"));
        (await Api.Post(path + "/loss", loss, owner)).Expect(200);
        const string root = "/v1/stock/reservations";
        var request = new { id = Guid.CreateVersion7(), warehouseId = from, items };
        (await Api.Post(root, request, owner)).Expect(201);
        (await Api.Post(root, request, owner)).Expect(200);
        Assert.Empty((await Api.Get(root, other)).Expect(200).AsArray());
        Assert.Single((await Api.Get(root + "?status=active&page=0&size=20", owner)).Expect(200).AsArray());
        var consume = root + "/" + request.id + "/consume";
        var first = partial with { id = Guid.CreateVersion7() };
        (await Api.Post(consume, first, other)).Expect(404);
        foreach (var retry in new[] { 1, 2 })
            Assert.Equal("1.0000", (await Api.Post(consume, first, owner)).Expect(200).S("items.0.remaining"));
        (await Api.Post(consume, first with { id = Guid.CreateVersion7() }, owner)).Expect(409);
        Assert.Equal("consumed", (await Api.Post(consume, loss with { id = Guid.CreateVersion7() }, owner)).Expect(200).S("status"));
        var stocks = await Balance(owner, "productId=" + productId);
        Assert.Equal("2.0000", Find(stocks, "warehouseId", from).S("quantity"));
        Assert.Equal("3.0000", Find(stocks, "warehouseId", to).S("quantity"));
    }
}
