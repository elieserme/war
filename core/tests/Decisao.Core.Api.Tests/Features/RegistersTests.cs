using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The registers of phase 1a (04 §5, §6) and the seed of a new company (02 §11)</summary>
[Collection("api")]
public sealed class RegistersTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private Task<long> Count(string company, string sql) => Api.Scalar<long>(sql, company);

    [Fact]
    public async Task TheSignupSeedsTheCompany()
    {
        var o = await Api.SignUp("Loja A");
        var units = (await Api.Get("/v1/units?sort=code&size=50", o)).Expect(200);
        Assert.Equal(["CX", "G", "HR", "KG", "L", "M", "M2", "ML", "PAR", "PC", "UN"], units.All("code"));
        Assert.Equal("3", units.AsArray().First(u => u.S("code") == "KG").S("decimals"));
        var stores = (await Api.Get("/v1/stores", o)).Expect(200);
        Assert.Equal(["MATRIZ"], stores.All("name"));
        Assert.Equal(o.CompanyId, stores[0].S("cnpj"));
        var warehouses = (await Api.Get("/v1/warehouses", o)).Expect(200);
        Assert.Equal(["D01"], warehouses.All("code"));
        Assert.Equal("true", warehouses[0].S("isDefault"));
        Assert.Equal(stores[0].S("id"), warehouses[0].S("storeId"));
        var c = o.CompanyId;
        Assert.Equal(7, await Count(c, "select count(*) from payment_method where tenant_id = public.core_tenant($1)"));
        Assert.Equal(4, await Count(c, "select count(*) from payment_term where tenant_id = public.core_tenant($1)"));
        Assert.Equal(3, await Count(c, "select count(*) from financial_account where tenant_id = public.core_tenant($1)"));
        Assert.Equal(19, await Count(c, "select count(*) from financial_category where tenant_id = public.core_tenant($1)"));
        Assert.Equal(8, await Count(c, "select count(*) from document_sequence where tenant_id = public.core_tenant($1)"));
        Assert.Equal(7, await Count(c, "select count(*) from role where is_system and tenant_id = public.core_tenant($1)"));
        Assert.Equal("Caixa da loja", await Api.Scalar<string>("""
            select a.name from payment_method m join financial_account a on a.tenant_id = m.tenant_id and a.id = m.financial_account_id
            where m.tenant_id = public.core_tenant($1) and m.kind = 'cash' and m.allows_change limit 1
            """, c));
    }

    [Fact]
    public async Task UnitsKeepTheirCodeInUpperCase()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/units", new { code = "dz", description = "Dúzia" });
        var unit = (await Api.Get("/v1/units/" + id, o)).Expect(200);
        Assert.Equal("DZ", unit.S("code"));
        Assert.Equal("0", unit.S("decimals"));
        (await Api.Post("/v1/units", new { code = "DZ", description = "Outra" }, o)).Expect(409);
        (await Api.Post("/v1/units", new { code = "X", description = "X", decimals = 5 }, o)).Invalid("decimals");
        (await Api.Post("/v1/units", new RawJson("""{"code": "X", "description": "X", "decimals": null}"""), o)).Problem(400, "bad_request");
        Assert.Equal(["DZ"], (await Api.Get("/v1/units?q=d%C3%BAz", o)).Expect(200).All("code"));
        Assert.Equal(["KG", "L"], (await Api.Get("/v1/units?decimals:gte=3&sort=code", o)).Expect(200).All("code"));
    }

    [Fact]
    public async Task AStoreGetsItsDefaultWarehouse()
    {
        var o = await Api.SignUp("Loja A");
        var store = await Api.Create(o, "/v1/stores", new { name = "Filial" });
        var warehouses = (await Api.Get("/v1/warehouses?storeId=" + store, o)).Expect(200);
        Assert.Equal(["D02"], warehouses.All("code"));
        Assert.Equal("Principal", warehouses[0].S("name"));
        Assert.Equal("true", warehouses[0].S("isDefault"));
        (await Api.Delete("/v1/stores/" + store, o)).Expect(204);
        Assert.Equal("[]", (await Api.Get("/v1/warehouses?storeId=" + store, o)).Expect(200).ToJsonString());
    }

    [Fact]
    public async Task StoreUsesTheFirstFreeWarehouseCodeWithinItsCompany()
    {
        var owner = await Api.SignUp("Loja A");
        var store = (await Api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        await Api.Create(owner, "/v1/warehouses", new { storeId = store, code = "D03", name = "Reserva" });
        var other = await Api.SignUp("Loja B");
        await Api.Create(other, "/v1/stores", new { name = "Filial B" });

        var branch = await Api.Create(owner, "/v1/stores", new { name = "Filial A" });
        var warehouses = (await Api.Get("/v1/warehouses?storeId=" + branch, owner)).Expect(200);
        Assert.Equal(["D02"], warehouses.All("code"));
        var path = "/v1/stores/" + branch;
        var image = (await Api.Put(path + "/image", Uploads.Image("store.png"), owner)).Expect(200);
        Assert.StartsWith("memory://", image.S("imageUrl"));
        Assert.Contains("_thumb", image.S("imageThumbUrl"));
        Assert.Equal(image.S("imageUrl"), (await Api.Get(path, owner)).Expect(200).S("imageUrl"));
        (await Api.Delete(path + "/image", owner)).Expect(204);
        var cleared = (await Api.Get(path, owner)).Expect(200);
        Assert.Equal("null", cleared.S("imageUrl"));
        Assert.Equal("null", cleared.S("imageThumbUrl"));
    }

    [Fact]
    public async Task AStoreHasOneDefaultWarehouse()
    {
        var o = await Api.SignUp("Loja A");
        var store = (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");
        var first = (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/warehouses", new { storeId = Values.UuidV7(), code = "x", name = "X" }, o)).Invalid("storeId");
        (await Api.Post("/v1/warehouses", new { code = "x", name = "X" }, o)).Invalid("storeId");
        var second = await Api.Create(o, "/v1/warehouses", new { storeId = store, code = "loja", name = "Loja" });
        var created = (await Api.Get("/v1/warehouses/" + second, o)).Expect(200);
        Assert.Equal("LOJA", created.S("code"));
        Assert.Equal("false", created.S("isDefault"));
        Assert.Equal("true", created.S("allowSale"));
        (await Api.Post("/v1/warehouses", new { storeId = store, code = "LOJA", name = "Outra" }, o)).Expect(409);
        (await Api.Put("/v1/warehouses/" + second, new { storeId = store, code = "LOJA", name = "Loja", isDefault = true }, o)).Expect(204);
        Assert.Equal([second], (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200).All("id"));
        Assert.Equal("false", (await Api.Get("/v1/warehouses/" + first, o)).Expect(200).S("isDefault"));
        (await Api.Put("/v1/warehouses/" + second, new { storeId = store, code = "LOJA", name = "Loja", isDefault = false }, o)).Invalid("isDefault");
        (await Api.Delete("/v1/warehouses/" + second, o)).Problem(409, "default_warehouse");
        (await Api.Delete("/v1/warehouses/" + first, o)).Expect(204);
    }
}
