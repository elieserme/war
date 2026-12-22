using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Creates an authenticated company for commercial API tests.</summary>
    private async Task<HttpClient> Shop(string number)
    {
        var c = Client();
        Use(c, await Call(c, "signup", Signup(Cnpj.WithDigits(number)), 201));
        return c;
    }

    /// <summary>Extracts the UUID returned by a resource endpoint.</summary>
    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();
    /// <summary>Creates a resource through the API and returns its assigned identifier.</summary>
    private static async Task<Guid> Create(HttpClient c, string path, object body) =>
        Id(await Call(c, "../" + path, body, 201));
    /// <summary>Looks up the unit used by product fixtures.</summary>
    private static async Task<Guid> UnitId(HttpClient c, string code = "UN") =>
        Id(Assert.Single((await Call(c, "../units?code=" + code)).EnumerateArray()));

    [Fact]
    public void CommercialDateChangesAtSaoPauloMidnight()
    {
        var clock = new DispatchClock { Time = new DateTimeOffset(2026, 1, 1, 2, 59, 59, TimeSpan.Zero) };
        Assert.Equal(new DateOnly(2025, 12, 31), Decisao.Api.Commercial.CommercialContext.BusinessDate(clock));
        clock.Time = clock.Time.AddSeconds(1);
        Assert.Equal(new DateOnly(2026, 1, 1), Decisao.Api.Commercial.CommercialContext.BusinessDate(clock));
    }

    [Fact]
    public async Task ProductPriceFiltersAndPagingPreserveListContract()
    {
        using var c = await Shop("451012340098");
        var unitId = await UnitId(c);
        var product = new { unitId, sku = "A", name = "Alpha", salePrice = "10.50" };
        var first = await Create(c, "products", product);
        var second = await Create(c, "products", product with { sku = "B", name = "Beta", salePrice = "11.00" });
        await Create(c, "products", product with { sku = "C", name = "Gamma", salePrice = "12.00" });

        const string path = "../products?salePrice:gte=10.50&salePrice:lt=12.00&sort=salePrice";
        using var page = await c.GetAsync(path + "&page=1&size=1");
        page.EnsureSuccessStatusCode();
        Assert.Equal("2", Assert.Single(page.Headers.GetValues("X-Total-Count")));
        var item = Assert.Single((await page.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal(second, Id(item));
        Assert.Equal("11.00", Value(item, "salePrice"));
        Assert.Equal(first, Id(Assert.Single((await Call(c, path + "&page=-1&size=0")).EnumerateArray())));
        Assert.Empty((await Call(c, path + "&page=2&size=1")).EnumerateArray());

        foreach (var filter in new[] { "salePrice:gte=10,50", "salePrice:lt=1,000" })
        {
            var error = await Call(c, "../products?" + filter, status: 422);
            Assert.Equal("validation_error", Value(error, "code"));
            Assert.True(error.GetProperty("errors").TryGetProperty("salePrice", out _));
        }
    }

    /// <summary>Checks package price conversion and stability of previously captured sales data.</summary>
    [Fact]
    public async Task ProductPackagePricingAndSnapshot()
    {
        using var c = await Shop("451012340001");
        var unitId = await UnitId(c);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var product = new { unitId, sku = "pa-1", name = "PAO FRANCES", costPrice = "2.1234", salePrice = "5.00" };
        var response = await Call(c, "../products", product, 201);
        Assert.Equal("5.00", Value(response, "salePrice"));
        Assert.Equal("2.1234", Value(response, "costPrice"));
        Assert.Equal(0, response.GetProperty("origin").GetInt16());
        var id = Id(response);
        var variant = Assert.Single((await Call(c, $"../variants?productId={id}")).EnumerateArray());
        Assert.True(variant.GetProperty("isDefault").GetBoolean());
        var variantId = Id(variant);
        var single = Assert.Single((await Call(c, $"../packages?variantId={variantId}")).EnumerateArray());
        Assert.Equal("1.0000", Value(single, "factor"));
        var packageId = await Create(c, "packages", new { variantId, unitId = await UnitId(c, "CX"), factor = "12" });
        await Create(c, "barcodes", new { packageId, code = "00012345600012" });
        var found = await Call(c, "../products/lookup?code=00012345600012");
        Assert.Equal(packageId, found.GetProperty("packageId").GetGuid());
        Assert.Equal("60.00", Value(found, "salePrice"));
        var priceListId = await Create(c, "price-lists", new { name = "Varejo" });
        await Create(c, "prices", new { priceListId, packageId, discountPercent = "10" });
        var price = new { priceListId, packageId, storeId, amount = "45.00", minQuantity = 2 };
        var priceId = await Create(c, "prices", price);
        var filters = $"../prices?priceListId={priceListId}&packageId={packageId}&storeId={storeId}";
        Assert.Equal(priceId, Id(Assert.Single((await Call(c, filters)).EnumerateArray())));
        Assert.Empty((await Call(c, $"../packages?variantId={variantId}&unitId={Guid.NewGuid()}")).EnumerateArray());
        await Call(c, "../variants?productId=invalid", status: 400);
        await Call(c, "../prices", price, 409);
        var quote = new { priceListId, packageId, storeId, quantity = 2 };
        var line = await Call(c, "../prices/quote", quote);
        Assert.Equal("24.0000", Value(line, "baseQuantity"));
        Assert.Equal("90.00", Value(line, "total"));
        Assert.Equal("54.00", Value(await Call(c, "../prices/quote", quote with { quantity = 1 }), "total"));
        Assert.Equal(HttpStatusCode.OK, (await c.PutAsJsonAsync("../products/" + id,
            product with { name = "PAO FRANCES BÁSICO" })).StatusCode);
        Assert.Equal("PAO FRANCES", Value(line, "name"));
        Assert.Equal("PAO FRANCES BÁSICO", Value(await Call(c, "../prices/quote", quote), "name"));
        Assert.Equal(HttpStatusCode.Conflict, (await c.DeleteAsync("../units/" + unitId)).StatusCode);
        await Call(c, "../prices/quote", quote with { storeId = Ids.New() }, 404);
    }

    /// <summary>Exercises catalog relationships across products, services and partners.</summary>
    [Fact]
    public async Task CategoryBrandGridServiceAndCustomer()
    {
        using var c = await Shop("451012340002");
        var root = await Create(c, "product-categories", new { name = "Roupas" });
        var categoryId = await Create(c, "product-categories", new { name = "Camisetas", parentId = root });
        var tree = await Call(c, "../product-categories/tree");
        Assert.Equal(categoryId, Id(tree[0].GetProperty("children")[0].GetProperty("data")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await c.PutAsJsonAsync("../product-categories/" + root, new { name = "Roupas", parentId = categoryId })).StatusCode);
        var brandId = await Create(c, "brands", new { name = "Demo", models = new[] { new { name = "Linha A" } } });
        Assert.Single((await Call(c, "../brands/" + brandId)).GetProperty("models").EnumerateArray());
        var productId = await Create(c, "products", new { name = "Camiseta", sku = "CM", brandId, categoryId,
            unitId = await UnitId(c), salePrice = 12 });
        var color = await Create(c, "colors", new { name = "Azul", rgb = "#0000ff" });
        var sizes = new[] { await Create(c, "sizes", new { name = "P" }), await Create(c, "sizes", new { name = "M" }) };
        var grid = new { colorIds = new[] { color }, sizeIds = sizes };
        var path = $"../products/{productId}/grid";
        var first = await Call(c, path, grid);
        var second = await Call(c, path, grid);
        Assert.Equal(2, first.GetArrayLength());
        Assert.Equal(Id(first[0]), Id(second[0]));
        Assert.NotEqual(Id(first[0]), Id(first[1]));
        Assert.Equal(productId, Id((await Call(c, "../products?categoryId=" + root))[0]));
        var service = await Call(c, "../products", new { name = "Ajuste", kind = "service", sku = "S1",
            unitId = await UnitId(c, "HR"), salePrice = 30 }, 201);
        Assert.False(service.GetProperty("controlsStock").GetBoolean());
        var customer = new { name = "Teste", personType = "individual", isCustomer = true, isSupplier = true,
            creditLimit = "100.50", contacts = new[] { new { name = "Contato" } } };
        await Create(c, "partners", customer);
        var partner = Assert.Single((await Call(c, "../partners?isSupplier=true")).EnumerateArray());
        Assert.Equal("100.50", Value(partner, "creditLimit"));
        Assert.True(Ids.IsV7(Id(partner.GetProperty("contacts")[0])));
        await Call(c, "../partners", new { personType = "individual", name = "X", document = "11111111111" }, 422);
    }

    /// <summary>Checks replay, scope isolation and propagation of deletion markers.</summary>
    [Fact]
    public async Task SyncRetryIsolationAndTombstone()
    {
        using var a = await Shop("451012340003");
        using var b = await Shop("451012340004");
        var unitId = await UnitId(a);
        var body = new { id = Ids.New(), name = "Teste", sku = "T-1", salePrice = 9, unitId };
        await Call(b, "../products", body, 422);
        Assert.Equal(body.id, await Create(a, "products", body));
        Assert.Equal(body.id, Id(await Call(a, "../products", body)));
        await Call(a, "../products", body with { name = "Outro" }, 409);
        await Call(b, "../products/" + body.id, status: 404);
        await Create(b, "products", body with { unitId = await UnitId(b) });
        var path = "../sync/changes?profile=mobile&limit=3";
        var cursor = "";
        var seen = 0;
        for (var i = 0; i < 20; i++)
        {
            var page = await Call(a, path + "&since=" + cursor);
            var rows = page.GetProperty("changes");
            Assert.InRange(rows.GetArrayLength(), 0, 3);
            seen += rows.EnumerateArray().Count(r => Value(r, "entity") == "product");
            cursor = Value(page, "cursor");
            if (!page.GetProperty("more").GetBoolean()) break;
        }
        Assert.Equal(1, seen);
        foreach (var invalid in new[] { "2026-12-19", "broken", new string('a',1025) })
            Assert.Equal("sync_reset",Value(await Call(a,path+"&since="+invalid,status:410),"code"));
        await Call(b, path + "&since=" + cursor, status: 410);
        await Call(a, "../sync/changes?since=" + cursor, status: 410);
        var empty = await Call(a, path + "&since=" + cursor);
        Assert.Empty(empty.GetProperty("changes").EnumerateArray());
        Assert.False(empty.GetProperty("more").GetBoolean());
        Assert.Equal(cursor, Value(empty, "cursor"));
        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync("../products/" + body.id)).StatusCode);
        var deletes = (await Call(a, path + "&since=" + cursor)).GetProperty("changes");
        Assert.Contains(deletes.EnumerateArray(), r => Value(r, "entity") == "product" && Value(r, "op") == "delete");
        var initial = (await Call(a, "../sync/changes")).GetProperty("changes");
        Assert.DoesNotContain(initial.EnumerateArray(), r => Id(r) == body.id && Value(r, "op") == "upsert");
        await using var check = db.Source.CreateCommand("SELECT count(*) FROM catalog.product");
        Assert.Equal(0L, await check.ExecuteScalarAsync());
    }

    /// <summary>Checks store-specific prices and removal of cost visibility after grant changes.</summary>
    [Fact]
    public async Task StorePricesCostRedactionAndPermissionReset()
    {
        using var owner = await Shop("451012340005");
        var me = await Call(owner, "me");
        var storeId = me.GetProperty("stores")[0].GetGuid();
        await Call(owner, "../billing/plan/trial", new {});
        var other = await Create(owner, "stores", new { name = "Filial" });
        var productId = await Create(owner, "products", new { name = "Ferramenta", sku = "TL",
            unitId = await UnitId(owner), salePrice = 20, costPrice = 12, markupPercent = 30 });
        var packageId = (await Call(owner, "../products/lookup?code=tl")).GetProperty("packageId").GetGuid();
        var priceListId = await Create(owner, "price-lists", new { name = "Balcão" });
        await Create(owner, "prices", new { priceListId, packageId, storeId, amount = 17 });
        var secretPrice = await Create(owner, "prices", new { priceListId, packageId, storeId = other, amount = 16 });
        var quote = new { priceListId, packageId, storeId, quantity = 1 };
        Assert.Equal("16.00", Value(await Call(owner, "../prices/quote", quote with { storeId = other }), "total"));
        var sellerRole = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        var email = Email("store-catalog");
        var roleIds = new[] { Id(sellerRole) };
        await Create(owner, "users/invitations", new { email, roleIds, storeIds = new[] { storeId } });
        using var seller = Client();
        var url = "invitations/" + await Link(email, "invite") + "/accept";
        var auth = await Call(seller, url, new { name = "Operador", password = Password });
        Use(seller, auth);
        Assert.Equal("17.00", Value(await Call(seller, "../prices/quote", quote), "total"));
        await Call(seller, "../prices/quote", quote with { storeId = other }, 404);
        await Call(seller, "../prices/" + secretPrice, status: 404);
        Assert.Single((await Call(seller, "../prices")).EnumerateArray());
        await Call(seller, "../products?sort=costPrice", status: 403);
        var item = await Call(seller, "../products/" + productId);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("costPrice").ValueKind);
        var page = await Call(seller, "../sync/changes");
        var changes = page.GetProperty("changes").EnumerateArray().ToArray();
        Assert.DoesNotContain(changes, x => Id(x) == secretPrice);
        var product = changes.Single(x => Id(x) == productId).GetProperty("data");
        foreach (var field in new[] { "costPrice", "averageCost", "markupPercent" })
            Assert.Equal(JsonValueKind.Null, product.GetProperty(field).ValueKind);
        var changed = await owner.PutAsJsonAsync("../users/" + Id(auth.GetProperty("user")),
            new { roleIds, storeIds = new[] { other }, status = "active" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        await Call(seller, "../sync/changes?since=" + Value(page, "cursor"), status: 410);
    }

    /// <summary>Races identical requests and expects one variant and one synchronization change.</summary>
    [Fact]
    public async Task SimultaneousReplayCreatesOneVariantAndOneChange()
    {
        using var c = await Shop("451012340006");
        var body = new { id = Ids.New(), sku = "A", name = "Teste", unitId = await UnitId(c), salePrice = "3.00" };
        var results = await Task.WhenAll(c.PostAsJsonAsync("../products", body), c.PostAsJsonAsync("../products", body));
        Assert.Equal(new[] { 200, 201 }, results.Select(x => (int)x.StatusCode).Order());
        Assert.Single((await Call(c, "../variants?productId=" + body.id)).EnumerateArray());
        var changes = (await Call(c, "../sync/changes")).GetProperty("changes");
        Assert.Single(changes.EnumerateArray(), row => Id(row) == body.id);
        await using var query = db.Source.CreateCommand("""
            SELECT count(*), bool_and(c.relrowsecurity AND c.relforcerowsecurity)
            FROM pg_class c INNER JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'catalog' AND c.relkind = 'r'
            """);
        await using var rows = await query.ExecuteReaderAsync();
        Assert.True(await rows.ReadAsync());
        Assert.Equal(19L, rows.GetInt64(0));
        Assert.True(rows.GetBoolean(1));
    }
}
