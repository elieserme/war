using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class LogicalRecoveryTests(ApiFixture fixture)
{
    [Fact]
    public async Task TrashPagesContainOnlyTheLatestDeletionWithinTheCompany()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja A");
        var other = await api.SignUp("Loja B");
        const string path = "/v1/brands";
        var first = await api.Create(owner, path, new { name = "Alpha" });
        var second = await api.Create(owner, path, new { name = "Beta" });
        var foreign = await api.Create(other, path, new { name = "Gamma" });
        (await api.Delete($"{path}/{first}", owner)).Expect(204);
        (await api.Delete($"{path}/{second}", owner)).Expect(204);
        (await api.Post($"{path}/{first}/restore", new RawJson("null"), owner)).Expect(200);
        Assert.Equal([second], (await api.Get($"{path}/trash", owner)).Expect(200).All("data.id"));
        (await api.Put($"{path}/{first}", new { name = "Updated" }, owner)).Expect(204);
        (await api.Delete($"{path}/{first}", owner)).Expect(204);
        (await api.Delete($"{path}/{foreign}", other)).Expect(204);

        var page = await api.Get($"{path}/trash?page=0&size=1", owner);
        Assert.Equal([first], page.Expect(200).All("data.id"));
        Assert.Equal(["UPDATED"], page.Expect(200).All("data.name"));
        Assert.Equal("2", page.Header("X-Total-Count"));
        Assert.Contains("page=1&size=1", page.Header("Link"));
        Assert.Equal([second], (await api.Get($"{path}/trash?page=1&size=1", owner)).Expect(200).All("data.id"));
        var empty = await api.Get($"{path}/trash?page=2&size=1", owner);
        Assert.Empty(empty.Expect(200).AsArray());
        Assert.Equal("2", empty.Header("X-Total-Count"));
        Assert.Equal([foreign], (await api.Get($"{path}/trash", other)).Expect(200).All("data.id"));
    }

    [Fact]
    public async Task ReusedCodeBlocksRestoreWithoutChangingEitherTenant()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("A");
        var other = await api.SignUp("B");
        var unit = new { code = "dz", description = "Dúzia" };
        var id = await api.Create(owner, "/v1/units", unit);
        var path = "/v1/units/" + id;
        (await api.Delete(path, other)).Expect(404);
        (await api.Delete(path, owner)).Expect(204);
        (await api.Get(path, owner)).Expect(404);
        (await api.Post(path + "/restore", new RawJson("null"), other)).Expect(404);
        var replacement = await api.Create(owner, "/v1/units", unit);
        (await api.Post(path + "/restore", new RawJson("null"), owner)).Expect(409);
        Assert.True(await api.Scalar<bool>("select deleted_at is not null from unit where tenant_id = public.core_tenant($1) and id = $2",
            owner.CompanyId, Guid.Parse(id)));
        (await api.Delete("/v1/units/" + replacement, owner)).Expect(204);
        Assert.Equal(id, (await api.Post(path + "/restore", new RawJson("null"), owner)).Expect(200).S("id"));
        Assert.Equal("create,delete,restore", await api.Scalar<string>("""
            select string_agg(action, ',' order by created_at) from audit_logs
            where tenant_id = public.core_tenant($1) and entity_id = $2
            """, owner.CompanyId, id));
    }

    [Fact]
    public async Task RestoringStoreKeepsWarehouseIdentity()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var id = await api.Create(owner, "/v1/stores", new { name = "Filial" });
        var path = "/v1/stores/" + id;
        var list = "/v1/warehouses?storeId=" + id;
        var warehouse = (await api.Get(list, owner)).Expect(200)[0].S("id");
        (await api.Delete(path, owner)).Expect(204);
        Assert.Empty((await api.Get(list, owner)).Expect(200).AsArray());
        (await api.Post(path + "/restore", new RawJson("null"), owner)).Expect(200);
        Assert.Equal([warehouse], (await api.Get(list, owner)).Expect(200).All("id"));
    }

    [Fact]
    public async Task DeletedProductCannotBeLookedUpOrRestoredWithAnInactiveUnit()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var unit = await api.Create(owner, "/v1/units", new { code = "BK", description = "Bloco" });
        var id = await api.Create(owner, "/v1/products", new { sku = "BOOK", name = "Livro", unitId = unit, salePrice = "10" });
        var path = "/v1/products/" + id;
        (await api.Delete(path, owner)).Expect(204);
        (await api.Get("/v1/products/lookup?code=BOOK", owner)).Expect(404);
        (await api.Delete("/v1/units/" + unit, owner)).Expect(204);
        (await api.Post(path + "/restore", new RawJson("null"), owner)).Expect(409);
        (await api.Get(path, owner)).Expect(404);
        (await api.Post($"/v1/units/{unit}/restore", new RawJson("null"), owner)).Expect(200);
        (await api.Post(path + "/restore", new RawJson("null"), owner)).Expect(200);
        Assert.Equal(id, (await api.Get("/v1/products/lookup?code=BOOK", owner)).Expect(200).S("id"));
    }
}
