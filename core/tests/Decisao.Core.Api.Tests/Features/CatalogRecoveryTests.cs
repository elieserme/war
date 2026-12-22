using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class CatalogRecoveryTests(ApiFixture fixture)
{
    [Fact]
    public async Task RestoreRetainsTheModelIdsAndConflictingNamesRollBack()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var outsider = await api.SignUp("Outra");
        var body = new { name = "Acme", models = new[] { new { name = "A" }, new { name = "B" } } };
        const string brands = "/v1/brands";
        var id = await api.Create(owner, brands, body);
        var path = $"{brands}/{id}";
        var original = (await api.Get(path, owner)).Expect(200);
        (await api.Delete(path, owner)).Expect(204);
        (await api.Get(path, owner)).Expect(404);
        Assert.Empty((await api.Get(brands, owner)).Expect(200).AsArray());
        Assert.Equal("0", (await api.Get(brands + "/count", owner)).Expect(200).ToJsonString());
        Assert.True(await api.Scalar<bool>(
            "select deleted_at is not null from brand where tenant_id = public.core_tenant($1) and id = $2",
            owner.CompanyId, Guid.Parse(id)));
        (await api.Post(path + "/restore", null, outsider)).Expect(404);
        var replacement = await api.Create(owner, brands, body);
        (await api.Post(path + "/restore", null, owner)).Expect(409);
        (await api.Delete($"{brands}/{replacement}", owner)).Expect(204);
        var restored = (await api.Post(path + "/restore", null, owner)).Expect(200);
        Assert.Equal(original["models"]!.ToJsonString(), restored["models"]!.ToJsonString());
        Assert.Equal("create,delete,restore", await api.Scalar<string>("""
            select string_agg(action, ',' order by created_at, id)
            from audit_logs where tenant_id = public.core_tenant($1) and entity_id = $2
            """, owner.CompanyId, id));
    }
}
