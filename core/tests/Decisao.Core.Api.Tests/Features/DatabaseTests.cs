using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class DatabaseTests(ApiFixture fixture)
{
    [Fact]
    public async Task ApiRunsWithoutSchemaOwnership()
    {
        await using var connection = new NpgsqlConnection(fixture.AppUrl);
        await connection.OpenAsync();
        await using var check = new NpgsqlCommand("""
            select not has_schema_privilege(current_user, 'public', 'CREATE')
               and not has_table_privilege(current_user, '"__EFMigrationsHistory"', 'UPDATE')
            """, connection);
        Assert.True(await check.ExecuteScalarAsync() is true);
        (await fixture.Api.Get("/health/ready")).Expect(200);
    }

    [Fact]
    public async Task TenantKeysArePrivateAndScopedToTheirCompany()
    {
        var api = fixture.Api;
        var first = await api.SignUp("Tenant A");
        var second = await api.SignUp("Tenant B");
        var key = await api.Scalar<Guid>("select public.core_tenant($1)", first.CompanyId);
        Assert.NotEqual(Guid.Empty, key);
        Assert.NotEqual(key, await api.Scalar<Guid>("select public.core_tenant($1)", second.CompanyId));
        Assert.Equal(1L, await api.Scalar<long>("select count(*) from store where tenant_id = $1", key));
        Assert.Equal(1L, await api.Scalar<long>("select count(*) from plan where is_default"));
        (await api.Get("/v1/billing/subscription", first)).Expect(200);
    }
}
