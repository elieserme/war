using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class RowAuditTests(ApiFixture fixture)
{
    [Fact]
    public async Task MovementBatchAuditsOnlyInsertedRowsAndRollsBackWithThem()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var unit = (await api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var product = await api.Create(owner, "/v1/products", new { sku = "TEST", name = "Item", unitId = unit, salePrice = "10" });
        var warehouse = (await api.Get("/v1/warehouses?isDefault=true", owner)).Expect(200)[0].S("id");
        var source = Guid.CreateVersion7();
        const string events = """
            select count(*) from audit_logs where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($1) and entity_name = 'StockMovement'
              and new_values->>'source_id' = $2
            """;
        var db = api.Services.GetRequiredService<DbSession>();
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await using (var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Parse(owner.UserId()), scope: company, tenant: tenant))
        {
            var insert = tx.Sql("""
                insert into stock_movement (company_uuid, id, average_cost_after, balance_after, created_at,
                    direction, occurred_at, product_id, quantity, reason, source_id, total_cost, unit_cost, warehouse_id)
                select public.core_company($1), id, 1, 1, now(), 'in', now(), $2, 1, 'adjustment', $3, 1, 1, $4
                from unnest($5::uuid[]) as batch(id)
                on conflict (company_uuid, id) do nothing
                """);
            object?[] args = [owner.CompanyId, Guid.Parse(product), source, Guid.Parse(warehouse), new[] { Guid.CreateVersion7(), Guid.CreateVersion7() }];
            Assert.Equal(2, await insert.ExecuteAsync(args, CancellationToken.None));
            Assert.Equal(0, await insert.ExecuteAsync(args, CancellationToken.None));
            var check = tx.Sql(events);
            Assert.Equal(2L, await check.ExecuteScalarAsync([owner.CompanyId, source.ToString()], CancellationToken.None));
        }
        Assert.Equal(0L, await api.Scalar<long>(events, owner.CompanyId, source.ToString()));
    }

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
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await using (var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Parse(owner.UserId()), scope: company, tenant: tenant))
        {
            var update = tx.Sql("update color set name = 'RED' where tenant_id = public.core_tenant($1) and id = $2");
            Assert.Equal(1, await update.ExecuteAsync([owner.CompanyId, Guid.Parse(id)], CancellationToken.None));
            var check = tx.Sql(query);
            Assert.Equal(2L, await check.ExecuteScalarAsync([owner.CompanyId, id], CancellationToken.None));
        }
        Assert.Equal(1L, await api.Scalar<long>(query, owner.CompanyId, id));
        Assert.Equal("GREEN", (await api.Get("/v1/colors/" + id, owner)).Expect(200).S("name"));
    }
}
