using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class StockTests
{
    [Fact]
    public async Task AdjustmentTargetsUseThePreviousLineBalanceAndSkipUnchangedTargets()
    {
        var owner = await Api.SignUp("Loja A");
        var warehouseId = await DefaultWarehouse(owner);
        var productId = await Product(owner, "A");
        var adjustment = (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId, reason = "adjustment",
            items = new object[]
            {
                new { productId, newQuantity = "4" },
                new { productId, newQuantity = "4" },
                new { productId, newQuantity = "7" },
                new { productId, direction = "out", quantity = "2" }
            }
        }, owner)).Expect(201);

        var movements = adjustment["movements"]!.AsArray();
        Assert.Equal(new[] { "4.0000", "7.0000", "5.0000" }, movements.Select(m => m.S("balanceAfter")));
        Assert.All(movements, m => Assert.Equal("5.0000", m.S("unitCost")));
        var page = await Api.Get($"/v1/stock/movements?sourceType=manual&sourceId={adjustment.S("id")}&size=1", owner);
        Assert.Single(page.Expect(200).AsArray());
        Assert.Equal("3", page.Header("X-Total-Count"));
    }

    [Fact]
    public async Task ConcurrentReversalsPreserveOriginAndProductCostPermissions()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var other = await Api.SignUp("Loja B");
        var productId = await Product(owner, "A");
        var adjustment = await Adjust(owner, await DefaultWarehouse(owner), "initial", new { productId, quantity = "2" });
        var original = adjustment["movements"]![0].S("id");
        var path = $"/v1/stock/movements/{original}/reverse";
        (await Action(path, other)).Problem(404, "not_found");
        var replies = await Task.WhenAll(Action(path, owner), Action(path, owner));
        var reversal = Assert.Single(replies, r => r.Status == 200).Expect(200);
        Assert.Single(replies, r => r.Status == 409).Problem(409, "already_reversed");
        Assert.Equal(original, reversal.S("reversalOf"));
        Assert.Equal(adjustment.S("id"), reversal.S("sourceId"));

        var stock = (await Api.Get($"/v1/products/{productId}/stock", seller)).Expect(200);
        Assert.Equal("0.0000", stock[0].S("quantity"));
        Assert.Null(stock[0]!["averageCost"]);
        var history = (await Api.Get($"/v1/products/{productId}/movements", seller)).Expect(200).AsArray();
        Assert.Equal(2, history.Count);
        Assert.All(history, m =>
        {
            Assert.Null(m!["unitCost"]);
            Assert.Null(m["totalCost"]);
            Assert.Null(m["averageCostAfter"]);
        });
    }
}
