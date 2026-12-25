using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class TenantScopeTests(ApiFixture fixture)
{
    private sealed record Scope(string CompanyId, Guid TenantId, Guid UserId, Guid CompanyUuid) : ITenantContext;

    [Fact]
    public async Task BothScopePredicatesRejectDeletedCompaniesAndMixedIdentifiers()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Scope");
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        var scope = new Scope(owner.CompanyId, tenant, Guid.Parse(owner.UserId()), company);
        var store = Guid.Parse((await api.Get("/v1/stores", owner)).Expect(200)[0].S("id"));
        await using var conn = new Npgsql.NpgsqlConnection(fixture.AppUrl);
        await conn.OpenAsync();
        async Task<bool> Visible(Scope current)
        {
            var query = new SqlQueryBuilder("select exists (select 1 from store s where s.id = ")
                .Bind(store).Push(" and s.tenant_id = ").BindActiveTenant(current, "s.").Push(" and s.deleted_at is null)");
            await using var cmd = new Npgsql.NpgsqlCommand(query.Sql, conn);
            foreach (var value in query.Parameters) cmd.Parameters.AddWithValue(value!);
            return await cmd.ExecuteScalarAsync() is true;
        }
        Task<bool> ByCode(string id) => GenericCrudEngine.ExistsAsync(conn, null, id, RegistersEndpoints.StoreSpec, store, CancellationToken.None);

        Assert.True(await Visible(scope));
        Assert.True(await ByCode(owner.CompanyId));
        Assert.False(await Visible(scope with { TenantId = Guid.NewGuid() }));
        Assert.False(await Visible(scope with { CompanyUuid = Guid.NewGuid() }));
        Assert.False(await ByCode(Values.Cnpj()));
        await api.Exec("update company set deleted_at = now() where tenant_id = $1 and company_uuid = $2", tenant, company);
        Assert.False(await Visible(scope));
        Assert.False(await ByCode(owner.CompanyId));
    }

    [Fact]
    public async Task RevocationAndRemoteSuspensionInvalidateWarmAccess()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        (await api.Get("/v1/colors", owner)).Expect(200);
        await api.Exec("update membership set status='suspended' where tenant_id=public.core_tenant($1)", owner.CompanyId);
        (await api.Get("/v1/colors", owner)).Problem(403, "membership_inactive");
        await api.Exec("update membership set status='active' where tenant_id=public.core_tenant($1)", owner.CompanyId);
        (await api.Post("/v1/auth/signout", null, owner)).Expect(204);
        (await api.Get("/v1/colors", owner)).Problem(401, "token_invalid");
        (await api.Post("/v1/colors", new { name = "blue" }, owner)).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task TransactionRejectsMismatchedTenantAndActor()
    {
        var api = fixture.Api;
        var a = await api.SignUp("A");
        var b = await api.SignUp("B");
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", a.CompanyId);
        var db = api.Services.GetRequiredService<DbSession>();
        var scope = new Scope(a.CompanyId, tenant, Guid.Parse(a.UserId()), await api.Scalar<Guid>("select public.core_company($1)", a.CompanyId));
        await Assert.ThrowsAsync<ProblemException>(() => db.BeginWriteAsync(scope with { CompanyId = b.CompanyId }));
        await Assert.ThrowsAsync<ProblemException>(() => db.BeginWriteAsync(scope with { UserId = Guid.Parse(b.UserId()) }));
        await using var tx = await db.BeginWriteAsync(scope);
        var check = tx.Sql("select current_setting('core.tenant_id')::uuid");
        Assert.Equal(tenant, await check.ExecuteScalarAsync([], CancellationToken.None));
        var wrong = tx.Sql("update store set name = name where tenant_id = $1");
        var otherTenant = await api.Scalar<Guid>("select public.core_tenant($1)", b.CompanyId);
        var failure = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => wrong.ExecuteAsync([otherTenant], CancellationToken.None));
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, failure.SqlState);
    }

    [Fact]
    public async Task SiblingCompanyIsNotAnImplicitMembershipOrWriteTarget()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("A");
        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var first = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        var other = Values.Cnpj();
        var second = await api.Scalar<Guid>("""
            insert into company(id, tenant_id, legal_name, trade_name, tax_regime)
            values ($1, $2, 'Outra', 'Outra', 'simples_nacional') returning company_uuid
            """, other, tenant);
        Assert.NotEqual(first, second);
        Assert.Equal(tenant, await api.Scalar<Guid>("select public.core_tenant($1)", other));
        var store = await api.Scalar<Guid>("""
            insert into store(company_uuid, id, name) values ($1, uuidv7(), 'MATRIZ') returning id
            """, second);
        (await api.Get($"/v1/stores/{store}", owner)).Expect(404);
        (await api.Post("/v1/auth/switch-tenant", new { tenantId = other }, owner)).Problem(403, "membership_inactive");
        var fk = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => api.Exec("""
            update warehouse set store_id = $1 where tenant_id = $2 and company_uuid = $3
            """, store, tenant, first));
        Assert.Equal(Npgsql.PostgresErrorCodes.ForeignKeyViolation, fk.SqlState);

        var db = api.Services.GetRequiredService<DbSession>();
        await using var tx = await db.BeginWriteAsync(new Scope(owner.CompanyId, tenant, Guid.Parse(owner.UserId()), first));
        var wrong = tx.Sql("update store set name = name where tenant_id = $1 and company_uuid = $2");
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => wrong.ExecuteAsync([tenant, second], CancellationToken.None));
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, error.SqlState);
    }
}
