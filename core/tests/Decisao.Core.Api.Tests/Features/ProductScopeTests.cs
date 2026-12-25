using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class ProductScopeTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task CalculationUsesTheActualUnitAndLookupStaysLocal()
    {
        var owner = await Api.SignUp("A");
        var other = await Api.SignUp("B");
        var unitId = (await Api.Get("/v1/units?code=KG", owner)).Expect(200)[0].S("id");
        var productId = await Api.Create(owner, "/v1/products", new { name = "Rice", sku = "P1", unitId, salePrice = "10" });
        var storeId = (await Api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        var order = new { storeId, items = new[] { new { productId, quantity = "1" } } };
        var calculation = (await Api.Post("/v1/sales-orders/calculate", order, owner)).Expect(200);
        Assert.Equal("KG", calculation["items"]![0].S("unitCode"));
        Assert.Equal(productId, (await Api.Get("/v1/products/lookup?code=p1", owner)).Expect(200).S("id"));
        (await Api.Get("/v1/products/lookup?code=p1", other)).Expect(404);
        (await Api.Get("/v1/products/" + productId, other)).Expect(404);
    }

    [Fact]
    public async Task BalancePageAndTotalIncludeOnlyDescendantsOfTheRequestedCategory()
    {
        var owner = await Api.SignUp("A");
        var unitId = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var warehouseId = (await Api.Get("/v1/warehouses?isDefault=true", owner)).Expect(200)[0].S("id");
        var parentId = await Api.Create(owner, "/v1/product-categories", new { name = "Parts" });
        var child = await Api.Create(owner, "/v1/product-categories", new { name = "Filters", parentId });
        var unrelated = await Api.Create(owner, "/v1/product-categories", new { name = "Tools" });
        Task<string> Create(string sku, string categoryId) => Api.Create(owner, "/v1/products",
            new { name = sku, sku, unitId, categoryId, salePrice = "10" });
        var ids = new[] { await Create("A", parentId), await Create("B", child), await Create("C", unrelated) };
        var items = ids.Select(productId => new { productId, quantity = "1", unitCost = "4" }).ToArray();
        (await Api.Post("/v1/stock/adjustments", new { warehouseId, reason = "initial", items }, owner)).Expect(201);

        for (var page = 0; page < 2; page++)
        {
            var result = await Api.Get($"/v1/stock/balances?categoryId={parentId}&size=1&page={page}", owner);
            Assert.Equal([ids[page]], result.Expect(200).All("productId"));
            Assert.Equal("2", result.Header("X-Total-Count"));
        }
        Assert.Empty((await Api.Get($"/v1/stock/balances?categoryId={Guid.NewGuid()}", owner)).Expect(200).AsArray());
    }

    [Fact]
    public async Task UnfilteredProductReadsAndUpdatesRequireBothKeys()
    {
        var owner = await Api.SignUp("A");
        var unitId = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var id = await Api.Create(owner, "/v1/products", new { name = "Rice", sku = "P1", unitId, salePrice = "10" });
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await Api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        var sibling = await Api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1,$2,'Sibling','Sibling','simples_nacional') returning company_uuid
            """, Values.Cnpj(), tenant);

        await using var conn = new NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        await using var visible = new NpgsqlCommand("select id from active_product", conn);
        await using var change = new NpgsqlCommand("update product set name='Other' where id=$1", conn);
        change.Parameters.AddWithValue(Guid.Parse(id));
        Assert.Null(await visible.ExecuteScalarAsync());
        Assert.Equal(0, await change.ExecuteNonQueryAsync());
        foreach (var (account, branch) in new[] { (tenant, sibling), (Guid.NewGuid(), company), (tenant, company) })
        {
            await using var tx = await conn.BeginTransactionAsync();
            await using var bind = new NpgsqlCommand("""
                select set_config('core.tenant_id',$1::uuid::text,true),
                       set_config('core.company_uuid',$2::uuid::text,true)
                """, conn, tx);
            bind.Parameters.AddWithValue(account);
            bind.Parameters.AddWithValue(branch);
            await bind.ExecuteNonQueryAsync();
            var allowed = account == tenant && branch == company;
            Assert.Equal(allowed ? Guid.Parse(id) : (Guid?)null, (Guid?)await visible.ExecuteScalarAsync());
            Assert.Equal(allowed ? 1 : 0, await change.ExecuteNonQueryAsync());
            await tx.RollbackAsync();
            Assert.Null(await visible.ExecuteScalarAsync());
        }
    }
}
