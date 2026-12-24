using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The products of the catalog (03 §5)</summary>
[Collection("api")]
public sealed class ProductTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> UnitId(Session o, string code) => (await Api.Get("/v1/units?code=" + code, o)).Expect(200)[0].S("id");

    private async Task<JsonObject> Product(Session o, string sku, JsonNode price) => new()
    {
        ["sku"] = sku, ["name"] = "Produto " + sku, ["unitId"] = await UnitId(o, "UN"), ["salePrice"] = price,
    };

    [Fact]
    public async Task ProductsAreSearchedAndLookedUp()
    {
        var o = await Api.SignUp("Loja A");
        var parts = await Api.Create(o, "/v1/product-categories", new { name = "Peças" });
        var filters = await Api.Create(o, "/v1/product-categories", new { name = "Filtros", parentId = parts });
        var oilBody = await Product(o, "oleo-5w30", "49.90");
        oilBody["barcode"] = "7891000315507";
        oilBody["categoryId"] = filters;
        var oil = await Api.Create(o, "/v1/products", oilBody);
        var filter = await Api.Create(o, "/v1/products", await Product(o, "FILTRO-1", "19.90"));
        var serviceBody = await Product(o, "TROCA", "80.00");
        serviceBody["kind"] = "service";
        var service = await Api.Create(o, "/v1/products", serviceBody);
        var created = (await Api.Get("/v1/products/" + oil, o)).Expect(200);
        Assert.Equal("OLEO-5W30", created.S("sku"));
        Assert.Equal("49.90", created.S("salePrice"));
        Assert.Equal("0.0000", created.S("costPrice"));
        Assert.Equal("[]", created["tags"]!.ToJsonString());
        Assert.Equal("false", (await Api.Get("/v1/products/" + service, o)).Expect(200).S("controlsStock"));
        var barcode = (await Api.Get("/v1/products/lookup?code=7891000315507", o)).Expect(200);
        Assert.True(JsonNode.DeepEquals(created, barcode));
        Assert.Equal(filter, (await Api.Get("/v1/products/lookup?code=filtro-1", o)).Expect(200).S("id"));
        (await Api.Get("/v1/products/lookup?code=000", o)).Expect(404);
        (await Api.Get("/v1/products/lookup", o)).Invalid("code");
        Assert.Equal([oil], (await Api.Get("/v1/products?q=OLEO", o)).Expect(200).All("id"));
        Assert.Equal([service], (await Api.Get("/v1/products?kind=service", o)).Expect(200).All("id"));
        // categoryId includes the subcategories
        Assert.Equal([oil], (await Api.Get("/v1/products?categoryId=" + parts, o)).Expect(200).All("id"));
        (await Api.Get("/v1/products?categoryId=abc", o)).Problem(400, "bad_request");
        Assert.Equal([oil, service], (await Api.Get("/v1/products?salePrice:gte=20&sort=salePrice", o)).Expect(200).All("id"));
        Assert.Equal([filter], (await Api.Get("/v1/products?salePrice:lt=20", o)).Expect(200).All("id"));
        // No product is below a minimum of 0; with a minimum, one without stock is
        Assert.Equal("[]", (await Api.Get("/v1/products?lowStock=true", o)).Expect(200).ToJsonString());
        // The unit and the category are in use
        (await Api.Delete("/v1/units/" + await UnitId(o, "UN"), o)).Expect(409);
        (await Api.Delete("/v1/product-categories/" + filters, o)).Expect(409);
    }

    [Fact]
    public async Task ProductPagesMatchIndividualRecordsForEachReader()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var first = await Product(owner, "A1", "10.50");
        first["description"] = "Peça com descrição";
        first["costPrice"] = "5.4321";
        first["tags"] = new JsonArray("novo", "azul");
        var a = await Api.Create(owner, "/v1/products", first);
        var b = await Api.Create(owner, "/v1/products", await Product(owner, "B2", "20"));
        await Api.Create(owner, "/v1/products", await Product(owner, "C3", "30"));
        foreach (var reader in new[] { owner, seller })
        {
            var page = await Api.Get("/v1/products?sort=sku&size=2", reader);
            var rows = page.Expect(200).AsArray();
            Assert.Equal("3", page.Header("X-Total-Count"));
            Assert.Contains("rel=\"next\"", page.Header("Link"));
            Assert.Equal(2, rows.Count);
            Assert.True(JsonNode.DeepEquals((await Api.Get("/v1/products/" + a, reader)).Expect(200), rows[0]));
            Assert.True(JsonNode.DeepEquals((await Api.Get("/v1/products/" + b, reader)).Expect(200), rows[1]));
            var empty = await Api.Get("/v1/products?sort=sku&size=2&page=2", reader);
            Assert.Empty(empty.Expect(200).AsArray());
            Assert.Equal("3", empty.Header("X-Total-Count"));
        }
    }

    [Fact]
    public async Task SearchKeepsExactTotalsAndLinksOnFullPartialAndMissingPages()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        foreach (var sku in new[] { "X1", "X2", "X3", "OTHER" })
            await Api.Create(owner, "/v1/products", await Product(owner, sku, "10"));

        var full = await Api.Get("/v1/products?q=X&size=2&sort=sku", seller);
        Assert.Equal(["X1", "X2"], full.Expect(200).All("sku"));
        Assert.Equal("3", full.Header("X-Total-Count"));
        Assert.Contains("rel=\"next\"", full.Header("Link"));

        var last = await Api.Get("/v1/products?q=X&size=2&sort=sku&page=1", seller);
        Assert.Equal(["X3"], last.Expect(200).All("sku"));
        Assert.Equal("3", last.Header("X-Total-Count"));
        Assert.Contains("rel=\"previous\"", last.Header("Link"));
        Assert.DoesNotContain("rel=\"next\"", last.Header("Link"));

        var beyond = await Api.Get("/v1/products?q=X&size=2&page=2", seller);
        Assert.Empty(beyond.Expect(200).AsArray());
        Assert.Equal("3", beyond.Header("X-Total-Count"));

        var empty = await Api.Get("/v1/products?q=missing", owner);
        Assert.Empty(empty.Expect(200).AsArray());
        Assert.Equal("0", empty.Header("X-Total-Count"));
    }

    [Fact]
    public async Task ProductsAreValidated()
    {
        var o = await Api.SignUp("Loja A");
        var body = await Product(o, "P1", "10");
        body["barcode"] = "7891000315508";
        (await Api.Post("/v1/products", body, o)).Invalid("barcode");
        body = await Product(o, "P1", "10");
        body["unitId"] = Values.UuidV7();
        (await Api.Post("/v1/products", body, o)).Invalid("unitId");
        (await Api.Post("/v1/products", await Product(o, "P1", "-1"), o)).Invalid("salePrice");
        body = await Product(o, "P1", "10");
        body["ncm"] = "123";
        (await Api.Post("/v1/products", body, o)).Invalid("ncm");
        body = await Product(o, "P1", "10");
        body["tags"] = new JsonArray("ok", " ");
        (await Api.Post("/v1/products", body, o)).Invalid("tags[1].<list element>");
        body = await Product(o, "P1", "10");
        body["minStock"] = "5";
        body["maxStock"] = "2";
        (await Api.Post("/v1/products", body, o)).Invalid("maxStock");
        await Api.Create(o, "/v1/products", await Product(o, "P1", "10"));
        (await Api.Post("/v1/products", await Product(o, "p1", "12"), o)).Expect(409);
    }

    [Fact]
    public async Task TheCostIsOnlyForWhoMaySeeIt()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var body = await Product(o, "P1", "10");
        body["costPrice"] = "6.1234";
        var id = await Api.Create(o, "/v1/products", body);
        var found = (await Api.Get("/v1/products/" + id, o)).Expect(200);
        Assert.Equal("6.1234", found.S("costPrice"));
        Assert.Equal("0.0000", found.S("averageCost"));
        found = (await Api.Get("/v1/products/" + id, seller)).Expect(200);
        Assert.Null(found["costPrice"]);
        Assert.Null(found["averageCost"]);
        Assert.True(JsonNode.DeepEquals(found, (await Api.Get("/v1/products/lookup?code=p1", seller)).Expect(200)));
        Assert.Null((await Api.Get("/v1/products", seller)).Expect(200)[0]!["costPrice"]);
        // averageCost is kept by the stock
        body["averageCost"] = "99";
        body["salePrice"] = "11";
        (await Api.Put("/v1/products/" + id, body, o)).Expect(204);
        found = (await Api.Get("/v1/products/" + id, o)).Expect(200);
        Assert.Equal("0.0000", found.S("averageCost"));
        Assert.Equal("11.00", found.S("salePrice"));
        // A null cost keeps the stored one
        body["costPrice"] = null;
        (await Api.Put("/v1/products/" + id, body, o)).Expect(204);
        Assert.Equal("6.1234", (await Api.Get("/v1/products/" + id, o)).Expect(200).S("costPrice"));
    }

    [Fact]
    public async Task PricesChangeInBulk()
    {
        var o = await Api.SignUp("Loja A");
        var a = await Api.Create(o, "/v1/products", await Product(o, "A", "10.00"));
        var b = await Api.Create(o, "/v1/products", await Product(o, "B", "19.99"));
        var c = await Api.Create(o, "/v1/products", await Product(o, "C", "5.00"));
        Assert.Equal("""{"updated":2}""",
            (await Api.Post("/v1/products/bulk-price", new { productIds = new[] { a, b }, mode = "percent", value = "10" }, o)).Expect(200).ToJsonString());
        async Task<string> Price(string id) => (await Api.Get("/v1/products/" + id, o)).Expect(200).S("salePrice");
        Assert.Equal("11.00", await Price(a));
        Assert.Equal("21.99", await Price(b));
        Assert.Equal("5.00", await Price(c));
        (await Api.Post("/v1/products/bulk-price", new { productIds = new[] { c }, mode = "fixed", value = "-6" }, o)).Invalid("value");
        (await Api.Post("/v1/products/bulk-price", new { mode = "fixed", value = "1" }, o)).Invalid("productIds");
        (await Api.Post("/v1/products/bulk-price", new { productIds = new[] { c }, mode = "x", value = "1" }, o)).Invalid("mode");
        // By category, with its subcategories
        var parts = await Api.Create(o, "/v1/product-categories", new { name = "Peças" });
        var body = await Product(o, "D", "1.00");
        body["categoryId"] = parts;
        var d = await Api.Create(o, "/v1/products", body);
        (await Api.Post("/v1/products/bulk-price", new { categoryId = parts, mode = "fixed", value = 0.5 }, o)).Expect(200);
        Assert.Equal("1.50", await Price(d));
        Assert.Equal(["create", "update"], (await Api.Get($"/v1/products/{d}/revisions", o)).Expect(200).All("type"));
    }

    [Fact]
    public async Task AProductOfAnotherCompanyIsNeverReferenced()
    {
        var a = await Api.SignUp("Loja A");
        var b = await Api.SignUp("Loja B");
        var category = await Api.Create(a, "/v1/product-categories", new { name = "Categoria de A" });
        var productB = await Api.Create(b, "/v1/products", await Product(b, "B1", "1"));
        var body = (await Api.Get("/v1/products/" + productB, b)).Expect(200).AsObject();
        body["categoryId"] = category;
        (await Api.Put("/v1/products/" + productB, body, b)).Invalid("categoryId");
        // Past the API too: the composite key (tenant_id, category_id) has no category of A in B
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Api.Scalar<object>(
            "update product set category_id = $1 where tenant_id = public.core_tenant($2) and id = $3", Guid.Parse(category), b.CompanyId, Guid.Parse(productB)));
        Assert.Equal("23503", error.SqlState);
    }

    [Fact]
    public async Task TheCatalogNeedsItsPermissions()
    {
        var owner = await Api.SignUp("Loja A");
        var sl = await Api.Member(owner, "seller");
        (await Api.Get("/v1/products", sl)).Expect(200);
        (await Api.Get("/v1/product-categories/tree", sl)).Expect(200);
        (await Api.Post("/v1/products/bulk-price", new { productIds = new[] { Values.UuidV7() }, mode = "fixed", value = "1" }, sl))
            .Problem(403, "forbidden");
        (await Api.Post("/v1/payment-terms", new { name = "X", installments = new[] { new { days = 0, percent = "100" } } }, sl)).Expect(403);
    }

    [Fact]
    public async Task ProductsHaveAnImageAndAGallery()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/products", await Product(o, "P1", "10"));
        var image = (await Api.Put($"/v1/products/{id}/image", Uploads.Image("p.png"), o)).Expect(200);
        Assert.StartsWith("memory://", image.S("imageUrl"));
        Assert.Contains("_thumb", image.S("imageThumbUrl"));
        var first = (await Api.Post($"/v1/products/{id}/images", Uploads.Image("1.png"), o)).Expect(201);
        Assert.Equal("0", first.S("sortOrder"));
        Assert.StartsWith("memory://", first.S("url"));
        var second = (await Api.Post($"/v1/products/{id}/images", Uploads.Image("2.png", "altText", "Lateral"), o)).Expect(201);
        Assert.Equal("1", second.S("sortOrder"));
        Assert.Equal("Lateral", second.S("altText"));
        string firstId = first.S("id"), secondId = second.S("id");
        var order = (await Api.Put($"/v1/products/{id}/images/order", new { imageIds = new[] { secondId, firstId } }, o)).Expect(200);
        Assert.Equal([secondId, firstId], order.All("id"));
        (await Api.Put($"/v1/products/{id}/images/order", new { imageIds = new[] { secondId } }, o)).Invalid("imageIds");
        (await Api.Delete($"/v1/products/{id}/images/{secondId}", o)).Expect(204);
        (await Api.Delete($"/v1/products/{id}/images/{secondId}", o)).Expect(404);
        Assert.Equal([firstId], (await Api.Get($"/v1/products/{id}/images", o)).Expect(200).All("id"));
        // The gallery goes with the product; the main image comes back with a restore
        (await Api.Delete($"/v1/products/{id}", o)).Expect(204);
        Assert.StartsWith("memory://", (await Api.Post($"/v1/products/{id}/restore", new RawJson("null"), o)).Expect(200).S("imageUrl"));
        Assert.Empty((await Api.Get($"/v1/products/{id}/images", o)).Expect(200).AsArray());
        (await Api.Get($"/v1/products/{Values.UuidV7()}/images", o)).Problem(404, "not_found");
        // A category has its image too; removed, it has none
        var category = await Api.Create(o, "/v1/product-categories", new { name = "Peças" });
        Assert.StartsWith("memory://", (await Api.Put($"/v1/product-categories/{category}/image", Uploads.Image("c.png"), o)).Expect(200).S("imageUrl"));
        (await Api.Delete($"/v1/product-categories/{category}/image", o)).Expect(204);
        Assert.Equal("null", (await Api.Get($"/v1/product-categories/{category}", o)).Expect(200).S("imageUrl"));
        // Another company does not reach the product
        var other = await Api.SignUp("Loja B");
        (await Api.Put($"/v1/products/{id}/image", Uploads.Image("p.png"), other)).Problem(404, "not_found");
    }
}
