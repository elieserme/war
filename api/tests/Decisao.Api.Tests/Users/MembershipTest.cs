using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Users;

// Invitations, members, roles and permissions (02 §5, 04 §2 and §4)
public sealed class MembershipTest(ApiFactory factory) : ApiTest(factory)
{
    [Fact]
    public async Task AnInvitedUserJoinsWithTheRole()
    {
        var owner = await Api.Signup("Loja A");
        var email = Api.Email("vendedor");
        var token = await Api.Invite(owner, email, "seller");
        // A second pending invitation to the same e-mail is refused
        (await Api.Post("/v1/users/invitations", new { email, roleIds = new[] { await Api.RoleId(owner, "seller") } }, owner))
            .Problem(409, "duplicate");
        var preview = (await Api.Get("/v1/auth/invitations/" + token)).Expect(200);
        Assert.False(preview["hasAccount"]!.GetValue<bool>());
        Assert.Equal("Loja A", preview["companyName"]!.GetValue<string>());
        (await Api.Post($"/v1/auth/invitations/{token}/accept", new { name = "Vendedor", password = "fraca" })).Problem(422, "validation_error");
        var auth = (await Api.Post($"/v1/auth/invitations/{token}/accept", new { name = "Vendedor", password = Api.Password })).Expect(200);
        Assert.Equal(["seller"], Strings(auth["roles"]));
        Assert.Equal(owner.CompanyId, auth["company"]!["id"]!.GetValue<string>());
        (await Api.Post($"/v1/auth/invitations/{token}/accept", new { name = "Vendedor", password = Api.Password })).Problem(404, "not_found");
    }

    [Fact]
    public async Task PermissionsComeFromTheRoles()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        (await Api.Get("/v1/colors", seller)).Expect(200);
        (await Api.Post("/v1/colors", new { name = "blue", rgb = "#00f" }, seller)).Problem(403, "forbidden");
        (await Api.Get("/v1/colors/trash", seller)).Expect(403);
        (await Api.Get("/v1/users", seller)).Expect(403);
        (await Api.Post("/v1/roles", new { code = "x", name = "x" }, seller)).Expect(403);
        var me = (await Api.Get("/v1/auth/me", seller)).Expect(200);
        Assert.Contains("colors.read", Strings(me["permissions"]));
        Assert.DoesNotContain("colors.create", Strings(me["permissions"]));
        // A custom role applies at once (the access cache is invalidated on every change)
        var editor = (await Api.Post("/v1/roles", new
        {
            code = "color_editor",
            name = "Editor de cores",
            permissionCodes = new[] { "colors.read", "colors.create" }
        }, owner)).Expect(201)["id"]!.GetValue<string>();
        (await Api.Post("/v1/roles", new { code = "bad", name = "Bad", permissionCodes = new[] { "nope.read" } }, owner)).Expect(422);
        (await Api.Put("/v1/users/" + await Api.MemberId(owner, seller.Email),
            new { roleIds = new[] { await Api.RoleId(owner, "seller"), editor }, status = "active" }, owner)).Expect(200);
        (await Api.Post("/v1/colors", new { name = "blue", rgb = "#00f" }, seller)).Expect(201);
    }

    [Fact]
    public async Task SystemRolesAreProtected()
    {
        var owner = await Api.Signup("Loja A");
        Assert.Equal(["admin", "finance", "manager", "owner", "seller", "stock_keeper", "technician"],
            Strings((await Api.Get("/v1/roles?sort=code", owner)).Expect(200), "code"));
        (await Api.Delete("/v1/roles/" + await Api.RoleId(owner, "seller"), owner)).Problem(409, "cannot_delete");
        (await Api.Put("/v1/roles/" + await Api.RoleId(owner, "owner"), new { code = "owner", name = "Dono", permissionCodes = Array.Empty<string>() },
            owner)).Problem(409, "conflict");
        Assert.Contains("catalog", Strings((await Api.Get("/v1/permissions", owner)).Expect(200), "module"));
    }

    [Fact]
    public async Task TheCompanyNeverLosesItsLastOwner()
    {
        var owner = await Api.Signup("Loja A");
        var member = await Api.MemberId(owner, owner.Email);
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { await Api.RoleId(owner, "admin") }, status = "active" }, owner))
            .Problem(409, "last_owner");
        (await Api.Delete("/v1/users/" + member, owner)).Problem(409, "last_owner");
    }

    [Fact]
    public async Task ASuspendedMemberLosesAccess()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        (await Api.Put("/v1/users/" + await Api.MemberId(owner, seller.Email),
            new { roleIds = new[] { await Api.RoleId(owner, "seller") }, status = "suspended" }, owner)).Expect(200);
        (await Api.Get("/v1/colors", seller)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = seller.RefreshToken })).Expect(401);
        (await Api.Post("/v1/auth/signin", new { email = seller.Email, password = Api.Password })).Problem(403, "membership_inactive");
    }

    [Fact]
    public async Task ARemovedMemberGoesToTheTrashAndComesBack()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        (await Api.Delete("/v1/users/" + member, owner)).Expect(204);
        Assert.Contains(member, (await Api.Get("/v1/users/trash", owner)).Expect(200).AsArray().Select(r => r!["data"]!["id"]!.GetValue<string>()));
        (await Api.Post($"/v1/users/{member}/restore", null, owner)).Expect(200);
        Assert.Equal(["create", "delete", "create"], Strings((await Api.Get($"/v1/users/{member}/revisions", owner)).Expect(200), "type"));
    }

    [Fact]
    public async Task OneUserWorksForTwoCompanies()
    {
        var ownerA = await Api.Signup("Loja A");
        var ownerB = await Api.Signup("Loja B");
        var token = await Api.Invite(ownerB, ownerA.Email, "admin");
        Assert.True((await Api.Get("/v1/auth/invitations/" + token)).Expect(200)["hasAccount"]!.GetValue<bool>());
        // An existing account accepts signed in as that user (or with its password)
        (await Api.Post($"/v1/auth/invitations/{token}/accept", new { })).Problem(401, "invalid_credentials");
        var joined = (await Api.Post($"/v1/auth/invitations/{token}/accept", new { }, ownerA)).Expect(200);
        Assert.Equal(ownerB.CompanyId, joined["company"]!["id"]!.GetValue<string>());
        Assert.Equal(["admin"], Strings(joined["roles"]));
        Assert.Equivalent(new[] { ownerA.CompanyId, ownerB.CompanyId }, Strings(joined["companies"], "tenantId"));
        var access = joined["accessToken"]!.GetValue<string>();
        var switched = (await Api.Send(HttpMethod.Post, "/v1/auth/switch-tenant", new { tenantId = ownerA.CompanyId }, access)).Expect(200);
        Assert.Equal(ownerA.CompanyId, switched["company"]!["id"]!.GetValue<string>());
        (await Api.Send(HttpMethod.Post, "/v1/auth/switch-tenant", new { tenantId = Api.Cnpj() }, access)).Problem(403, "membership_inactive");
        var signin = (await Api.Post("/v1/auth/signin", new { email = ownerA.Email, password = Api.Password, tenantId = ownerB.CompanyId })).Expect(200);
        Assert.Equal(ownerB.CompanyId, signin["company"]!["id"]!.GetValue<string>());
    }

    // Decimals travel as strings with the scale of their column (01 §5)
    [Fact]
    public async Task DecimalsAreStrings()
    {
        var owner = await Api.Signup("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        var roles = new[] { await Api.RoleId(owner, "seller") };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active", commissionPercent = "12.5" }, owner)).Expect(200);
        Assert.Equal("12.5000", (await Api.Get("/v1/users/" + member, owner)).Expect(200)["commissionPercent"]!.GetValue<string>());
        // A number is taken too
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active", commissionPercent = 7 }, owner)).Expect(200);
        Assert.Equal("7.0000", (await Api.Get("/v1/users/" + member, owner)).Expect(200)["commissionPercent"]!.GetValue<string>());
    }
}
