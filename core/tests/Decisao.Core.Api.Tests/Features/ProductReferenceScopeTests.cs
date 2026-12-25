using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class ProductReferenceScopeTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task RecursiveSearchScopesBothPageAndDeferredCount()
    {
        var owner = await Api.SignUp("A");
        var other = await Api.SignUp("B");
        const string categories = "/v1/product-categories";
        var parent = await Api.Create(owner, categories, new { name = "Parts" });
        var categoryId = await Api.Create(owner, categories, new { name = "Filters", parentId = parent });
        var unitId = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        foreach (var sku in new[] { "P1", "P2", "P3" })
            await Api.Create(owner, "/v1/products", new { sku, name = "Filter " + sku, categoryId, unitId, salePrice = "10" });

        var query = $"?q=Filter&categoryId={parent}&sort=sku";
        foreach (var page in new[] { 0, 1, 2 })
        {
            var response = await Api.Get("/v1/products" + query + $"&size=2&page={page}", owner);
            Assert.Equal(2 - page, response.Expect(200).AsArray().Count);
            Assert.Equal("3", response.Header("X-Total-Count"));
        }
        Assert.Equal(["P1", "P2", "P3"], (await Api.Get("/v1/products/export" + query + "&format=json", owner)).Expect(200).All("sku"));
        Assert.Empty((await Api.Get("/v1/products" + query, other)).Expect(200).AsArray());
        (await Api.Get($"{categories}/{parent}", other)).Expect(404);
        (await Api.Get($"/v1/units/{unitId}", other)).Expect(404);
        (await Api.Post(categories, new { name = "Other", parentId = parent }, other)).Invalid("parentId");
    }

    [Fact]
    public async Task UnfilteredViewsRequireMatchingTenantAndCompany()
    {
        var owner = await Api.SignUp("A");
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await Api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        var sibling = await Api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1,$2,'Sibling','Sibling','simples_nacional') returning company_uuid
            """, Values.Cnpj(), tenant);
        await Api.Create(owner, "/v1/product-categories", new { name = "Local" });
        await Api.Exec("insert into product_category(company_uuid,id,name,slug,active,sort_order) values ($1,uuidv7(),'Sibling','sibling',true,0)", sibling);
        await Api.Exec("insert into unit(company_uuid,id,code,description,decimals) values ($1,uuidv7(),'ZZ','Sibling',0)", sibling);

        await using var conn = new NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        await using var visible = new NpgsqlCommand("""
            select count(distinct company_uuid) from (
                select company_uuid from active_unit union all select company_uuid from active_product_category
            ) rows
            """, conn);
        Assert.Equal(0L, await visible.ExecuteScalarAsync());
        await using var tx = await conn.BeginTransactionAsync();
        await using var bind = new NpgsqlCommand("""
            select set_config('core.tenant_id',$1::uuid::text,true),
                   set_config('core.company_uuid',$2::uuid::text,true)
            """, conn, tx);
        bind.Parameters.AddWithValue(Guid.NewGuid());
        bind.Parameters.AddWithValue(company);
        await bind.ExecuteNonQueryAsync();
        Assert.Equal(0L, await visible.ExecuteScalarAsync());
        bind.Parameters[0].Value = tenant;
        await bind.ExecuteNonQueryAsync();
        Assert.Equal(1L, await visible.ExecuteScalarAsync());
        await using var own = new NpgsqlCommand("""
            select count(*) from active_unit cross join active_product_category
            where code='UN' and name='Local'
            """, conn, tx);
        Assert.Equal(1L, await own.ExecuteScalarAsync());
        await tx.RollbackAsync();
        Assert.Equal(0L, await visible.ExecuteScalarAsync());
    }
}
