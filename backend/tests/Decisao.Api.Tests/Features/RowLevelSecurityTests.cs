using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Api.Tests.Features;

/// <summary>
/// The isolation of the companies in the database itself (ISO 27001 A.8.3): row level
/// security on every company table, so SQL without the filter of the API, run as the role of
/// the API, still sees and changes only the rows of the company of its session.
/// </summary>
[Collection("api")]
public sealed class RowLevelSecurityTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task EveryCompanyTableHasItsForcedPolicy()
    {
        await using var db = new NpgsqlConnection(fixture.AdminUrl);
        await db.OpenAsync();
        await using var command = new NpgsqlCommand("""
            select c.relname::text from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'public' and c.relkind = 'r'
                and exists (select 1 from pg_attribute a where a.attrelid = c.oid and a.attname = 'tenant_id' and not a.attisdropped)
                and not (c.relrowsecurity and c.relforcerowsecurity
                    and exists (select 1 from pg_policy p where p.polrelid = c.oid and p.polname = 'tenant_isolation'))
            order by 1
            """, db);
        var unprotected = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                unprotected.Add(reader.GetString(0));
            }
        }
        Assert.Empty(unprotected);
        await using var tables = new NpgsqlCommand("""
            select count(*)::int from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'public' and c.relkind = 'r' and c.relrowsecurity
            """, db);
        Assert.Equal(TenantTables.Names.Length, (int)(await tables.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task TheRoleOfTheApiIsSubjectToIt()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        Assert.Null(await DatabaseSetup.RowSecurityProblem(scope.ServiceProvider.GetRequiredService<AppDbContext>()));
        // Rows only: it owns no table, so it cannot turn the policies off
        await using var db = await Open(null);
        await using var owned = new NpgsqlCommand("select count(*)::int from pg_tables where schemaname = 'public' and tableowner = current_user", db);
        Assert.Equal(0, (int)(await owned.ExecuteScalarAsync())!);
        var e = await Assert.ThrowsAsync<PostgresException>(() => Exec(db, "alter table color disable row level security"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, e.SqlState);
    }

    [Fact]
    public async Task RawSqlOfTheApiRoleSeesOnlyTheCompanyOfItsSession()
    {
        var a = await Api.SignUp("Loja A");
        var b = await Api.SignUp("Loja B");
        var colorOfA = await Api.Create(a, "/v1/colors", new { name = "Azul" });
        var colorOfB = await Api.Create(b, "/v1/colors", new { name = "Verde" });

        // Without a company in the session, no company table has rows
        await using (var none = await Open(null))
        {
            Assert.Equal(0L, await Count(none, "select count(*) from color"));
            Assert.Equal(0L, await Count(none, "select count(*) from store"));
        }

        await using var db = await Open(a.CompanyId);
        // No tenant_id in the SQL: the policy filters
        Assert.Equal(1L, await Count(db, $"select count(*) from color where id in ('{colorOfA}', '{colorOfB}')"));
        Assert.Equal(0L, await Count(db, $"select count(*) from color where tenant_id = '{b.CompanyId}'"));
        // The rows of B are not changed nor deleted
        Assert.Equal(0, await Exec(db, $"update color set name = 'X' where id = '{colorOfB}'"));
        Assert.Equal(0, await Exec(db, $"delete from color where id = '{colorOfB}'"));
        // A row is not written to B, nor moved to it
        var insert = await Assert.ThrowsAsync<PostgresException>(() =>
            Exec(db, $"insert into color (tenant_id, id, name) values ('{b.CompanyId}', gen_random_uuid(), 'X')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, insert.SqlState);
        var move = await Assert.ThrowsAsync<PostgresException>(() =>
            Exec(db, $"update color set tenant_id = '{b.CompanyId}' where id = '{colorOfA}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, move.SqlState);

        Assert.Equal("VERDE", (await Api.Get("/v1/colors/" + colorOfB, b)).Expect(200).S("name"));
    }

    [Fact]
    public async Task TheApiSwitchesTheCompanyOfAPooledConnection()
    {
        // One connection, so each request takes the one the previous left with its company
        await using var api = await fixture.Start("DATABASE_MAX_CONNECTIONS", "1");
        var a = await api.SignUp("Loja A");
        var b = await api.SignUp("Loja B");
        var colorOfA = await api.Create(a, "/v1/colors", new { name = "Azul" });
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(["AZUL"], (await api.Get("/v1/colors?q=azul", a)).Expect(200).All("name"));
            Assert.Empty((await api.Get("/v1/colors?q=azul", b)).Expect(200).AsArray());
            (await api.Get("/v1/colors/" + colorOfA, b)).Expect(404);
        }
        // A failed write rolls its setting back; the next request still finds its own rows
        (await api.Post("/v1/colors", new { name = "" }, a)).Expect(422);
        Assert.Single((await api.Get("/v1/colors?q=azul", a)).Expect(200).AsArray());
    }

    /// <summary>A connection as the role of the API, with this company in its session (or none)</summary>
    private async Task<NpgsqlConnection> Open(string? company)
    {
        var db = new NpgsqlConnection(fixture.AppUrl);
        await db.OpenAsync();
        if (company is not null)
        {
            await using var set = new NpgsqlCommand("select set_config('app.tenant_id', $1, false)", db);
            set.Parameters.Add(new NpgsqlParameter { Value = company });
            await set.ExecuteNonQueryAsync();
        }
        return db;
    }

    private static async Task<long> Count(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<int> Exec(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return await command.ExecuteNonQueryAsync();
    }
}
