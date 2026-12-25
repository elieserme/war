using Decisao.Core.Api.Tests.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class CatalogProbeTests(ApiFixture fixture)
{
    [Fact]
    public async Task BrandChangesAreAuditedExactlyOnceAndRemainInTheRightCompany()
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        var id = await api.Create(a, "/v1/brands", new { name = "First" });
        var path = "/v1/brands/" + id;
        (await api.Get(path, b)).Expect(404);
        (await api.Put(path, new { name = "Second" }, a)).Expect(204);
        (await api.Delete(path, a)).Expect(204);
        (await api.Get(path, a)).Expect(404);
        (await api.Post(path + "/restore", new { }, a)).Expect(200);
        Assert.Equal("SECOND", (await api.Get(path, a)).Expect(200).S("name"));
        Assert.Equal("create,update,delete,restore", await api.Scalar<string>("""
            select string_agg(action, ',' order by created_at,id) from audit_logs
            where tenant_id=public.core_tenant($1) and company_uuid=public.core_company($1)
              and entity_id=$2 and user_id is not null
            """, a.CompanyId, id));
        Assert.Equal("FIRST/SECOND", await api.Scalar<string>("""
            select (old_values->>'name') || '/' || (new_values->>'name') from audit_logs
            where tenant_id=public.core_tenant($1) and entity_id=$2 and action='update'
            """, a.CompanyId, id));
    }

    [Fact]
    public async Task CompareEfVisibilityWithUnfilteredSqlAndCheckAuditCoverage()
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        var first = await api.Create(a, "/v1/brands", new { name = "A" });
        var other = await api.Create(b, "/v1/brands", new { name = "B" });
        Assert.Equal([first], (await api.Get("/v1/brands", a)).Expect(200).All("id"));
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", a.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", a.CompanyId);
        await using var conn = new NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var read = new NpgsqlCommand("select count(*) from brand where id=any($1)", conn, tx);
        read.Parameters.AddWithValue(new[] { Guid.Parse(first), Guid.Parse(other) });
        var forced = Environment.GetEnvironmentVariable("JIT_FORCE_RLS") == "1";
        Assert.Equal(forced ? 0L : 2L, await read.ExecuteScalarAsync());
        await using var bind = new NpgsqlCommand("""
            select set_config('core.tenant_id',$1::uuid::text,true),
                   set_config('core.company_uuid',$2::uuid::text,true)
            """, conn, tx);
        bind.Parameters.AddWithValue(tenant);
        bind.Parameters.AddWithValue(company);
        await bind.ExecuteNonQueryAsync();
        Assert.Equal(forced ? 1L : 2L, await read.ExecuteScalarAsync());
        await using var write = new NpgsqlCommand("""
            update brand set name='TEMP' where tenant_id=$1 and company_uuid=$2 and id=$3
            """, conn, tx);
        write.Parameters.AddWithValue(tenant);
        write.Parameters.AddWithValue(company);
        write.Parameters.AddWithValue(Guid.Parse(first));
        Assert.Equal(1, await write.ExecuteNonQueryAsync());
        await using var log = new NpgsqlCommand("""
            select count(*) from audit_logs where tenant_id=$1 and company_uuid=$2 and entity_id=$3 and action='update'
            """, conn, tx);
        log.Parameters.AddWithValue(tenant);
        log.Parameters.AddWithValue(company);
        log.Parameters.AddWithValue(first);
        // Negative control. This update bypassed the EF interceptor.
        Assert.Equal(0L, await log.ExecuteScalarAsync());
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task ReusedContextsDoNotShareKeysOrTrackedRows()
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        var first = await api.Create(a, "/v1/brands", new { name = "A" });
        var other = await api.Create(b, "/v1/brands", new { name = "B" });
        for (var pass = 0; pass < 4; pass++)
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(async i =>
            {
                var (owner, id, foreign) = (i + pass) % 2 == 0 ? (a, first, other) : (b, other, first);
                Assert.Equal([id], (await api.Get("/v1/brands", owner)).Expect(200).All("id"));
                Assert.Equal(id, (await api.Get("/v1/brands/" + id, owner)).Expect(200).S("id"));
                (await api.Get("/v1/brands/" + foreign, owner)).Expect(404);
            }));
        }
    }
}
