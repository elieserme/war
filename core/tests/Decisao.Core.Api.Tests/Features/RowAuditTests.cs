using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class RowAuditTests(ApiFixture fixture)
{
    [Fact]
    public async Task DirectWritesAreLoggedOnceWithActorButWithoutTokens()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var id = Values.UuidV7();
        var path = $"/v1/sync/devices/{id}";
        (await api.Put(path, new { platform = "android", name = "One", pending = 0, pushToken = "ExponentPushToken[abc]" }, owner)).Expect(201);
        (await api.Put(path, new { platform = "android", name = "Two", pending = 2 }, owner)).Expect(200);
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_logs
            where tenant_id = public.core_tenant($1) and entity_name = 'SyncDevice' and entity_id = $2
              and user_id = $3 and action = 'update'
              and old_values->>'name' = 'One' and new_values->>'name' = 'Two'
              and not (old_values ? 'push_token' or new_values ? 'push_token')
            """, owner.CompanyId, id.ToString(), Guid.Parse(owner.UserId())));
        var error = await Assert.ThrowsAsync<PostgresException>(() => api.Exec("""
            update audit_logs set action = 'invalid' where tenant_id = public.core_tenant($1) and entity_id = $2
            """, owner.CompanyId, id.ToString()));
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
    }

    [Fact]
    public async Task RollbackRemovesTheAuditEntryWithTheMutation()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var id = await api.Create(owner, "/v1/colors", new { name = "Green", rgb = "#0f0" });
        var db = api.Services.GetRequiredService<DbSession>();
        const string query = "select count(*) from audit_logs where tenant_id = public.core_tenant($1) and entity_id = $2";
        await using (var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Parse(owner.UserId())))
        {
            await using var update = tx.CreateCommand("update color set name = 'RED' where tenant_id = public.core_tenant($1) and id = $2");
            update.Parameters.AddWithValue(owner.CompanyId);
            update.Parameters.AddWithValue(Guid.Parse(id));
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
            await using var check = tx.CreateCommand(query);
            check.Parameters.AddWithValue(owner.CompanyId);
            check.Parameters.AddWithValue(id);
            Assert.Equal(2L, await check.ExecuteScalarAsync());
        }
        Assert.Equal(1L, await api.Scalar<long>(query, owner.CompanyId, id));
        Assert.Equal("GREEN", (await api.Get("/v1/colors/" + id, owner)).Expect(200).S("name"));
    }
}
