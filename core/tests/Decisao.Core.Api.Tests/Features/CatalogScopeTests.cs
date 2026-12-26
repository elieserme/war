using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class CatalogScopeTests(ApiFixture fixture)
{
    [Fact]
    public async Task ScopedPagesExportsAndRestoresPreserveTheSameCompany()
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        const string path = "/v1/colors";
        var first = await api.Create(a, path, new { name = "Alpha" });
        var second = await api.Create(a, path, new { name = "Beta" });
        await api.Create(b, path, new { name = "Gamma" });
        var page = await api.Get(path + "?page=1&size=1&sort=name", a);
        Assert.Equal([second], page.Expect(200).All("id"));
        Assert.Equal("2", page.Header("X-Total-Count"));
        Assert.Equal("2", (await api.Get(path + "/count", a)).Text);
        var filtered = await api.Get(path + "?q=Alpha", a);
        Assert.Equal([first], filtered.Expect(200).All("id"));
        Assert.Equal("1", filtered.Header("X-Total-Count"));
        Assert.Equal([first], (await api.Get(path + "/export?format=json&q=Alpha", a)).Expect(200).All("id"));
        Assert.Equal("2", (await api.Get(path + "/count?q=Alpha", a)).Text);
        Assert.Equal([first, second], (await api.Get(path + "/export?format=json&sort=name", a)).Expect(200).All("id"));
        Assert.DoesNotContain("GAMMA", (await api.Get(path + "/export", a)).Text);
        (await api.Delete(path + "/" + first, a)).Expect(204);
        Assert.Equal("1", (await api.Get(path + "/count", a)).Text);
        Assert.Equal([second], (await api.Get(path, a)).Expect(200).All("id"));
        Assert.Equal([second], (await api.Get(path + "/export?format=json", a)).Expect(200).All("id"));
        Assert.Equal([first], (await api.Get(path + "/trash", a)).Expect(200).All("data.id"));
        (await api.Post($"{path}/{first}/restore", new RawJson("null"), b)).Expect(404);
        var restored = (await api.Post($"{path}/{first}/restore", new RawJson("null"), a)).Expect(200);
        Assert.Equal(first, restored.S("id"));
        Assert.Equal("ALPHA", (await api.Get(path + "/" + first, a)).Expect(200).S("name"));
        Assert.Equal(["create", "delete", "create"], (await api.Get($"{path}/{first}/revisions", a)).Expect(200).All("type"));
    }

    [Fact]
    public async Task ConcurrentPagesReuseOnlySqlAcrossCompaniesAndFilters()
    {
        var api = fixture.Api;
        const string path = "/v1/colors";
        var owners = new[] { await api.SignUp("A"), await api.SignUp("B") };
        var names = new[] { "ALPHA", "BETA" };
        var ids = new string[2, 2];
        for (var company = 0; company < owners.Length; company++)
            for (var row = 0; row < names.Length; row++)
                ids[company, row] = await api.Create(owners[company], path, new { name = names[row] });

        for (var round = 0; round < 3; round++)
        {
            await Task.WhenAll(Enumerable.Range(0, 8).Select(async index =>
            {
                var company = index % 2;
                var row = index / 2 % 2;
                var filtered = index >= 4;
                var query = filtered ? $"q={names[row]}" : $"page={row}";
                var page = await api.Get($"{path}?size=1&sort=name&{query}", owners[company]);
                Assert.Equal([ids[company, row]], page.Expect(200).All("id"));
                Assert.Equal(filtered ? "1" : "2", page.Header("X-Total-Count"));
            }));
        }
    }

    [Theory]
    [InlineData("contract_template", "/v1/contract-templates")]
    [InlineData("color", "/v1/colors")]
    [InlineData("cost_center", "/v1/cost-centers")]
    [InlineData("service_order_question", "/v1/service-order-questions")]
    public async Task ApplicationRoleRequiresBothKeysEvenWhenTheQueryOmitsFilters(string table, string path)
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        object Body(string label) => table switch
        {
            "contract_template" => new { kind = "sale", name = label, body = label },
            "service_order_question" => new { question = label, answerType = "text" },
            _ => new { name = label }
        };
        var id = await api.Create(a, path, Body("Alpha"));
        await api.Create(b, path, Body("Beta"));
        Assert.Equal(id, (await api.Get($"{path}/{id}", a)).Expect(200).S("id"));
        (await api.Get($"{path}/{id}", b)).Expect(404);
        Assert.Equal("1", (await api.Get(path + "/count", a)).Text);
        Assert.Equal([id], (await api.Get(path + "/export?format=json", a)).Expect(200).All("id"));
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", a.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", a.CompanyId);
        var sibling = await api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1, $2, 'Sibling', 'Sibling', 'simples_nacional') returning company_uuid
            """, Values.Cnpj(), tenant);
        var insertSql = table switch
        {
            "contract_template" => "insert into contract_template(company_uuid,id,kind,name,body) values ($1,uuidv7(),'service_order','TEST','TEST')",
            "color" => "insert into color(company_uuid,id,name) values ($1,uuidv7(),'TEST')",
            "cost_center" => "insert into cost_center(company_uuid,id,name,active) values ($1,uuidv7(),'TEST',true)",
            "service_order_question" => "insert into service_order_question(company_uuid,id,question) values ($1,uuidv7(),'TEST')",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        await api.Exec(insertSql, sibling);
        await using var conn = new NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        await using var active = new NpgsqlCommand($"select row_security_active('public.{table}')", conn);
        Assert.True(await active.ExecuteScalarAsync() is true);
        await using var count = new NpgsqlCommand($"select count(*) from active_{table}", conn);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
        await using var insert = new NpgsqlCommand(insertSql, conn);
        insert.Parameters.AddWithValue(company);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);

        await using var tx = await conn.BeginTransactionAsync();
        await using var bind = new NpgsqlCommand("select set_config('core.tenant_id',$1::uuid::text,true)", conn, tx);
        bind.Parameters.AddWithValue(tenant);
        await bind.ExecuteNonQueryAsync();
        Assert.Equal(0L, await count.ExecuteScalarAsync());
        await using var branch = new NpgsqlCommand("select set_config('core.company_uuid',$1::uuid::text,true)", conn, tx);
        branch.Parameters.AddWithValue(company);
        await branch.ExecuteNonQueryAsync();
        Assert.Equal(1L, await count.ExecuteScalarAsync());
        await using var read = new NpgsqlCommand($"select id from {table}", conn, tx);
        Assert.Equal(Guid.Parse(id), await read.ExecuteScalarAsync());
        await using var update = new NpgsqlCommand($"update {table} set updated_at=now() where company_uuid=$1", conn, tx);
        update.Parameters.AddWithValue(sibling);
        Assert.Equal(0, await update.ExecuteNonQueryAsync());
        await tx.RollbackAsync();
        (await api.Delete($"{path}/{id}", a)).Expect(204);
        (await api.Post($"{path}/{id}/restore", new RawJson("null"), b)).Expect(404);
        (await api.Post($"{path}/{id}/restore", new RawJson("null"), a)).Expect(200);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }
}
