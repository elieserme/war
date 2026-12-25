using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class ProductSearchTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task ShortTermsMatchPartialFieldsAndKeepLiteralWildcards()
    {
        var owner = await Api.SignUp("Loja A");
        var unit = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var item = await Api.Create(owner, "/v1/products", new
        {
            sku = "AP12", name = "Óleo 5%_!", barcode = "7891000315507", unitId = unit, salePrice = "10"
        });
        await Api.Create(owner, "/v1/products", new
        {
            sku = "12", name = "Top", unitId = unit, salePrice = "12"
        });

        foreach (var term in new[] { " p1 ", "OL", "ól", "55", "%", "_", "!", "%_", "_!" })
        {
            var page = await Api.Get("/v1/products?q=" + Uri.EscapeDataString(term), owner);
            Assert.Equal([item], page.Expect(200).All("id"));
            Assert.Equal("1", page.Header("X-Total-Count"));
        }
    }

    [Fact]
    public async Task ShortSearchPreservesScopeOrderTotalsAndExport()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var seller = await Api.Member(owner, "seller");
        var unit = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var foreignUnit = (await Api.Get("/v1/units?code=UN", other)).Expect(200)[0].S("id");
        await Api.Create(other, "/v1/products", new { sku = "AP1", name = "Outro", unitId = foreignUnit, salePrice = "4" });
        foreach (var sku in new[] { "CP1", "BP1", "AP1" })
            await Api.Create(owner, "/v1/products", new { sku, name = "Item", unitId = unit, salePrice = "10" });
        var removed = await Api.Create(owner, "/v1/products", new { sku = "0P1", name = "Removido", unitId = unit, salePrice = "10" });
        (await Api.Delete("/v1/products/" + removed, owner)).Expect(204);

        const string path = "/v1/products?q=p1&sort=sku&size=2";
        var page = await Api.Get(path, seller);
        Assert.Equal(["AP1", "BP1"], page.Expect(200).All("sku"));
        Assert.Equal("3", page.Header("X-Total-Count"));
        Assert.Contains("rel=\"next\"", page.Header("Link"));
        var last = await Api.Get(path + "&page=1", seller);
        Assert.Equal(["CP1"], last.Expect(200).All("sku"));
        Assert.Equal("3", last.Header("X-Total-Count"));
        Assert.DoesNotContain("rel=\"next\"", last.Header("Link"));
        var export = await Api.Get("/v1/products/export?q=p1&sort=sku&format=json", owner);
        Assert.Equal(["AP1", "BP1", "CP1"], export.Expect(200).All("sku"));
    }
}
