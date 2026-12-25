using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class BrandScopeTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task FullPartialAndMissingPagesKeepModelsInScope()
    {
        var a = await Api.SignUp("A");
        var b = await Api.SignUp("B");
        const string path = "/v1/brands";
        var foreign = await Api.Create(b, path, new { name = "A", models = new[] { new { name = "Foreign" } } });
        foreach (var name in new[] { "A", "B", "C" })
            await Api.Create(a, path, new { name, models = new[] { new { name = name + "2" }, new { name = name + "1" } } });

        for (var page = 0; page <= 2; page++)
        {
            var result = await Api.Get($"{path}?size=2&sort=name&page={page}", a);
            var rows = result.Expect(200).AsArray();
            Assert.Equal("3", result.Header("X-Total-Count"));
            Assert.Equal(2 - page, rows.Count);
            for (var i = 0; i < rows.Count; i++)
            {
                var name = ((char)('A' + 2 * page + i)).ToString();
                Assert.Equal(name, rows[i].S("name"));
                Assert.Equal([name + "2", name + "1"], rows[i]!["models"].All("name"));
            }
        }
        (await Api.Get($"{path}/{foreign}", a)).Expect(404);
        Assert.Equal(["A", "B", "C"], (await Api.Get(path + "/export?format=json&sort=name", a)).Expect(200).All("name"));

        var unitId = (await Api.Get("/v1/units?code=UN", a)).Expect(200)[0].S("id");
        object Product(string brandId) => new { name = "Item", sku = "P", unitId, salePrice = "10", brandId };
        (await Api.Post("/v1/products", Product(foreign), a)).Invalid("brandId");
        var local = (await Api.Get(path + "?name=A", a)).Expect(200)[0].S("id");
        await Api.Create(a, "/v1/products", Product(local));
        (await Api.Delete($"{path}/{local}", a)).Expect(409);
    }

    [Fact]
    public async Task BothPoliciesRequireBothKeysEvenWithoutApplicationFilters()
    {
        var owner = await Api.SignUp("A");
        var id = await Api.Create(owner, "/v1/brands", new { name = "Local", models = new[] { new { name = "First" } } });
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await Api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        var sibling = await Api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1,$2,'Sibling','Sibling','simples_nacional') returning company_uuid
            """, Values.Cnpj(), tenant);
        await Api.Exec("insert into brand(company_uuid,id,name) values ($1,$2,'Sibling')", sibling, Guid.Parse(id));
        await Api.Exec("insert into brand_model(company_uuid,id,brand_id,name) values ($1,uuidv7(),$2,'Other')", sibling, Guid.Parse(id));

        await using var conn = new NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        await using var counts = new NpgsqlCommand("""
            select (select count(*) from brand) + (select count(*) from brand_model)
                 + (select count(*) from active_brand) + (select count(*) from active_brand_model)
            """, conn);
        Assert.Equal(0L, await counts.ExecuteScalarAsync());
        await using var insert = new NpgsqlCommand(
            "insert into brand_model(company_uuid,id,brand_id,name) values ($1,uuidv7(),$2,'Blocked')", conn);
        insert.Parameters.AddWithValue(company);
        insert.Parameters.AddWithValue(Guid.Parse(id));
        var denied = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);

        await using var tx = await conn.BeginTransactionAsync();
        await using var bind = new NpgsqlCommand("select set_config('core.tenant_id',$1::uuid::text,true)", conn, tx);
        bind.Parameters.AddWithValue(tenant);
        await bind.ExecuteNonQueryAsync();
        Assert.Equal(0L, await counts.ExecuteScalarAsync());
        await using var branch = new NpgsqlCommand("select set_config('core.company_uuid',$1::uuid::text,true)", conn, tx);
        branch.Parameters.AddWithValue(company);
        await branch.ExecuteNonQueryAsync();
        Assert.Equal(4L, await counts.ExecuteScalarAsync());
        await using var model = new NpgsqlCommand("select name from active_brand_model", conn, tx);
        Assert.Equal("FIRST", await model.ExecuteScalarAsync());
        await using var update = new NpgsqlCommand("update brand_model set name='Other' where company_uuid=$1", conn, tx);
        update.Parameters.AddWithValue(sibling);
        Assert.Equal(0, await update.ExecuteNonQueryAsync());
        await tx.RollbackAsync();
        Assert.Equal(0L, await counts.ExecuteScalarAsync());
    }
}
