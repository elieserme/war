using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class AuthorizedDetailTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task MissingMembershipDoesNotExposeScopedDetail()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        var path = "/v1/colors/" + await Api.Create(owner, "/v1/colors", new { name = "Blue" });
        (await Api.Get(path, seller)).Expect(200);
        await Api.Exec("""
            update membership set deleted_at = now()
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
            """, owner.CompanyId, Guid.Parse(member));
        (await Api.Get(path, seller)).Problem(403, "membership_inactive");
        (await Api.Get(path, owner)).Expect(200);
    }

    [Fact]
    public async Task RemovingOneOfThreeRolesHidesCostWithoutRevokingProductAccess()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        var unit = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var product = await Api.Create(owner, "/v1/products", new
        {
            sku = "P1", name = "Produto", unitId = unit, salePrice = "12", costPrice = "4.25"
        });
        var path = "/v1/products/" + product;
        var roles = new[] { await Api.RoleId(owner, "seller"), await Api.RoleId(owner, "technician"),
            await Api.RoleId(owner, "stock_keeper") };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles }, owner)).Expect(200);
        var me = (await Api.Get("/v1/auth/me", seller)).Expect(200);
        Assert.Equal("""["seller","stock_keeper","technician"]""", me["roles"]!.ToJsonString());
        Assert.Single(me["permissions"]!.AsArray(), p => (string?)p == "products.read");
        Assert.Equal("4.2500", (await Api.Get(path, seller)).Expect(200).S("costPrice"));

        (await Api.Put("/v1/users/" + member, new { roleIds = roles[..2] }, owner)).Expect(200);
        var restricted = (await Api.Get(path, seller)).Expect(200);
        Assert.Equal(product, restricted.S("id"));
        Assert.True(restricted.AsObject().ContainsKey("costPrice"));
        Assert.Null(restricted["costPrice"]);
    }

    [Fact]
    public async Task SameTokenSeesRoleChangesAndSuspensionOnTheNextDetailRead()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        var sellerRole = await Api.RoleId(owner, "seller");
        var limited = await Api.Create(owner, "/v1/roles", new
        {
            code = "only_units", name = "Unidades", permissionCodes = new[] { "units.read" }
        });
        var id = await Api.Create(owner, "/v1/colors", new { name = "Azul" });
        var url = "/v1/colors/" + id;
        (await Api.Get(url, seller)).Expect(200);
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { limited }, status = "active" }, owner)).Expect(200);
        (await Api.Get(url, seller)).Problem(403, "forbidden");
        (await Api.Get("/v1/colors/" + Guid.NewGuid(), seller)).Problem(403, "forbidden");
        (await Api.Get("/v1/colors/invalid", seller)).Problem(403, "forbidden");

        // Only the second role in code order grants colors.read.
        var roles = new[] { limited, sellerRole };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active" }, owner)).Expect(200);
        Assert.Equal(id, (await Api.Get(url, seller)).Expect(200).S("id"));
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "suspended" }, owner)).Expect(200);
        (await Api.Get(url, seller)).Problem(403, "membership_inactive");
    }

    [Fact]
    public async Task MissingAndDeletedDetailsDoNotMaskSessionRevocation()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var category = await Api.Create(owner, "/v1/product-categories", new { name = "Peças" });
        var path = "/v1/product-categories/" + category;
        (await Api.Get(path, other)).Problem(404, "not_found");
        (await Api.Get(path, owner)).Expect(200);
        (await Api.Delete(path, owner)).Expect(204);
        (await Api.Get(path, owner)).Problem(404, "not_found");
        var unit = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var unitPath = "/v1/units/" + unit;
        (await Api.Get(unitPath, owner)).Expect(200);
        (await Api.Get(unitPath, other)).Problem(404, "not_found");
        var color = await Api.Create(owner, "/v1/colors", new { name = "Blue" });
        (await Api.Post("/v1/auth/signout", new { refreshToken = owner.RefreshToken }, owner)).Expect(204);
        (await Api.Get("/v1/colors/" + color, owner)).Problem(401, "token_invalid");
        (await Api.Get("/v1/colors/" + Guid.NewGuid(), owner)).Problem(401, "token_invalid");
        (await Api.Get(unitPath, owner)).Problem(401, "token_invalid");
        (await Api.Get(path, owner)).Problem(401, "token_invalid");
        (await Api.Get("/v1/products/" + Guid.NewGuid(), owner)).Problem(401, "token_invalid");
    }
}
