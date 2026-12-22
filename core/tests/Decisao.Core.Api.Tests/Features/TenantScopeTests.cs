using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class TenantScopeTests(ApiFixture fixture)
{
    private sealed record Scope(string CompanyId, Guid TenantId, Guid UserId) : ITenantContext;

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
        var scope = new Scope(a.CompanyId, tenant, Guid.Parse(a.UserId()));
        await Assert.ThrowsAsync<ProblemException>(() => db.BeginWriteAsync(scope with { CompanyId = b.CompanyId }));
        await Assert.ThrowsAsync<ProblemException>(() => db.BeginWriteAsync(scope with { UserId = Guid.Parse(b.UserId()) }));
        await using var tx = await db.BeginWriteAsync(scope);
        await using var check = tx.CreateCommand("select current_setting('core.tenant_id')::uuid");
        Assert.Equal(tenant, await check.ExecuteScalarAsync());
        await using var wrong = tx.CreateCommand("update store set name = name where tenant_id = $1");
        wrong.Parameters.AddWithValue(await api.Scalar<Guid>("select public.core_tenant($1)", b.CompanyId));
        var failure = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => wrong.ExecuteNonQueryAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, failure.SqlState);
    }
}
