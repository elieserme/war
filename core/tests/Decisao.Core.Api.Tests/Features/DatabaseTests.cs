using Decisao.Core.Api.Migrations;
using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class DatabaseTests(ApiFixture fixture)
{
    [Fact]
    public async Task JournalMatchesEmbeddedScripts()
    {
        var expected = typeof(CoreMigrator).Assembly.GetManifestResourceNames()
            .Where(name => name.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        var applied = await fixture.Api.Scalar<string[]>(
            "select array_agg(scriptname::text order by schemaversionsid) from dbup.schema_versions");
        Assert.Equal(expected, applied);
    }

    [Fact]
    public async Task InitialMigrationRefusesAnExistingDatabase()
    {
        var name = $"occupied_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(fixture.AdminUrl);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"create database {name}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            var target = new NpgsqlConnectionStringBuilder(fixture.AdminUrl) { Database = name, Pooling = false };
            await using var db = new NpgsqlConnection(target.ConnectionString);
            await db.OpenAsync();
            await using var setup = new NpgsqlCommand("create table existing_record (id integer)", db);
            await setup.ExecuteNonQueryAsync();
            var error = Assert.Throws<PostgresException>(() => CoreMigrator.Upgrade(target.ConnectionString));
            Assert.Contains("empty database", error.MessageText);
            await using var check = new NpgsqlCommand("""
                select to_regclass('public.existing_record') is not null
                   and to_regclass('public.tenant') is null and to_regnamespace('dbup') is null
                """, db);
            Assert.True(await check.ExecuteScalarAsync() is true);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"drop database {name}", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task ApiRunsWithoutSchemaOwnership()
    {
        await using var connection = new NpgsqlConnection(fixture.AppUrl);
        await connection.OpenAsync();
        await using var check = new NpgsqlCommand("""
            select not has_schema_privilege(current_user, 'public', 'CREATE')
               and not has_schema_privilege(current_user, 'dbup', 'USAGE')
               and not has_schema_privilege(current_user, 'dbup', 'CREATE')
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
