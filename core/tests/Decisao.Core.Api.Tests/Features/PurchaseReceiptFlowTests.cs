using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class PurchaseTests
{
    [Fact]
    public async Task ConcurrentDraftsCannotReceiveTheSameOrderBalanceTwice()
    {
        var owner = await Api.SignUp("Loja");
        var product = await Product(owner, "A");
        var order = await Api.Create(owner, "/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = product, quantity = "3", unitCost = "4" }));
        var path = $"/v1/purchase-orders/{order}";
        (await Action(path + "/send", owner)).Expect(200);
        var first = (await Action(path + "/receive", owner)).Expect(201).S("id");
        var second = (await Action(path + "/receive", owner)).Expect(201).S("id");

        var results = await Task.WhenAll(Action($"/v1/purchase-receipts/{first}/confirm", owner),
            Action($"/v1/purchase-receipts/{second}/confirm", owner));
        var confirmed = Assert.Single(results, r => r.Status == 200).Expect(200);
        Assert.Single(results, r => r.Status == 409).Problem(409, "invalid_status");
        var pending = confirmed.S("id") == first ? second : first;
        Assert.Equal("draft", (await Api.Get("/v1/purchase-receipts/" + pending, owner)).Expect(200).S("status"));
        Assert.Equal("3.0000", (await Api.Get(path, owner)).Expect(200).S("items.0.receivedQuantity"));
        Assert.Single((await Api.Get($"/v1/products/{product}/movements", owner)).Expect(200).AsArray());
        Assert.Single((await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", owner)).Expect(200).AsArray());

        (await Action("/v1/purchase-receipts/" + confirmed.S("id") + "/cancel", owner)).Expect(200);
        Assert.Equal("sent", (await Api.Get(path, owner)).Expect(200).S("status"));
        (await Action($"/v1/purchase-receipts/{pending}/confirm", owner)).Expect(200);
        Assert.Equal("3.0000", (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("0.quantity"));
    }

    [Fact]
    public async Task ALinkedLineCannotConsumeTheBalanceOfADifferentProduct()
    {
        var owner = await Api.SignUp("Loja");
        var product = await Product(owner, "A");
        var other = await Product(owner, "B");
        var order = await Api.Create(owner, "/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = product, quantity = "2", unitCost = "4" }));
        var path = $"/v1/purchase-orders/{order}";
        (await Action(path + "/send", owner)).Expect(200);
        var draft = (await Action(path + "/receive", owner)).Expect(201);
        var receipt = "/v1/purchase-receipts/" + draft.S("id");
        draft["items"]![0]!["productId"] = other;
        (await Api.Put(receipt, draft, owner)).Expect(204);
        (await Action(receipt + "/confirm", owner)).Invalid("items[0].productId");
        Assert.Equal("sent", (await Api.Get(path, owner)).Expect(200).S("status"));
        Assert.Empty((await Api.Get($"/v1/products/{other}/movements", owner)).Expect(200).AsArray());
        Assert.Empty((await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", owner)).Expect(200).AsArray());
    }

    [Fact]
    public async Task RepeatedProductsKeepLineOrderAndTheLastExplicitSalePrice()
    {
        var owner = await Api.SignUp("Loja");
        var product = await Product(owner, "A");
        var other = await Product(owner, "B");
        var draft = await Api.Create(owner, "/v1/purchase-receipts", new
        {
            supplierId = await Supplier(owner), warehouseId = await FirstWarehouse(owner), generatePayable = false,
            items = new object[]
            {
                new { productId = product, quantity = "2", unitCost = "4", updateSalePrice = true, newSalePrice = "12" },
                new { productId = other, quantity = "1", unitCost = "7", description = "Descrição da nota" },
                new { productId = product, quantity = "2", unitCost = "6" },
            },
        });
        var confirmed = (await Action($"/v1/purchase-receipts/{draft}/confirm", owner)).Expect(200);
        Assert.Equal(["Produto A", "Descrição da nota", "Produto A"], confirmed["items"].All("description"));
        var updated = (await Api.Get("/v1/products/" + product, owner)).Expect(200);
        Assert.Equal("6.0000", updated.S("costPrice"));
        Assert.Equal("5.0000", updated.S("averageCost"));
        Assert.Equal("12.00", updated.S("salePrice"));
        Assert.Equal("7.0000", (await Api.Get("/v1/products/" + other, owner)).Expect(200).S("costPrice"));
    }

    [Fact]
    public async Task MissingLotRollsBackOrderBalanceBeforeCorrectedReceiptIsConfirmed()
    {
        var owner = await Api.SignUp("Loja");
        var unitId = (await Api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var product = await Api.Create(owner, "/v1/products", new
        {
            sku = "LOTE", name = "Produto rastreado", tracking = "lot", unitId, salePrice = "8",
        });
        var order = await Api.Create(owner, "/v1/purchase-orders", Order(await Supplier(owner), await Store(owner),
            new { productId = product, quantity = "2", unitCost = "4" }));
        var path = $"/v1/purchase-orders/{order}";
        (await Action(path + "/send", owner)).Expect(200);
        var draft = (await Action(path + "/receive", owner)).Expect(201);
        var receipt = "/v1/purchase-receipts/" + draft.S("id");

        (await Action(receipt + "/confirm", owner)).Invalid("items[0].lots");
        var unchanged = (await Api.Get(path, owner)).Expect(200);
        Assert.Equal("sent", unchanged.S("status"));
        Assert.Equal("0.0000", unchanged.S("items.0.receivedQuantity"));
        Assert.Equal("draft", (await Api.Get(receipt, owner)).Expect(200).S("status"));
        Assert.Empty((await Api.Get($"/v1/products/{product}/movements", owner)).Expect(200).AsArray());
        Assert.Empty((await Api.Get("/v1/financial-titles?sourceType=purchase_receipt", owner)).Expect(200).AsArray());

        draft["items"]![0]!["lots"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { new { code = "L1", quantity = "2" } });
        (await Api.Put(receipt, draft, owner)).Expect(204);
        (await Action(receipt + "/confirm", owner)).Expect(200);
        Assert.Equal("received", (await Api.Get(path, owner)).Expect(200).S("status"));
        Assert.Single((await Api.Get($"/v1/products/{product}/movements", owner)).Expect(200).AsArray());
    }
}
