using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Invitations, members, roles and permissions (02 §5, 04 §2)</summary>
[Collection("api")]
public sealed class MembershipTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task AnInvitedUserJoinsWithTheRole()
    {
        var owner = await Api.SignUp("Loja A");
        var address = Values.Email("vendedor");
        var token = await Api.Invite(owner, address, "seller");
        // A second pending invitation to the same e-mail is refused
        var seller = await Api.RoleId(owner, "seller");
        (await Api.Post("/v1/users/invitations", new { email = address, roleIds = new[] { seller } }, owner)).Problem(409, "duplicate");
        Assert.Equal("pending", (await Api.Get("/v1/users/invitations", owner)).Expect(200)[0].S("status"));
        var preview = (await Api.Get("/v1/auth/invitations/" + token)).Expect(200);
        Assert.Equal("false", preview.S("hasAccount"));
        Assert.Equal("Loja A", preview.S("companyName"));
        var accept = $"/v1/auth/invitations/{token}/accept";
        (await Api.Post(accept, new { name = "Vendedor", password = "fraca" })).Invalid("password");
        (await Api.Post(accept, new { password = TestApi.Password })).Invalid("name");
        var auth = (await Api.Post(accept, new { name = "Vendedor", password = TestApi.Password })).Expect(200);
        Assert.Equal("""["seller"]""", auth["roles"]!.ToJsonString());
        Assert.Equal(owner.CompanyId, auth.S("company.id"));
        (await Api.Post(accept, new { name = "Vendedor", password = TestApi.Password })).Problem(404, "not_found");
        Assert.Equal("accepted", (await Api.Get("/v1/users/invitations", owner)).Expect(200)[0].S("status"));
    }

    [Fact]
    public async Task InvitationsCanBeResentAndRevoked()
    {
        var o = await Api.SignUp("Loja A");
        var address = Values.Email("convidado");
        var first = await Api.Invite(o, address, "seller");
        var id = (await Api.Get("/v1/users/invitations", o)).Expect(200)[0].S("id");
        (await Api.Post($"/v1/users/invitations/{id}/resend", new RawJson("null"), o)).Expect(200);
        var second = await Api.MailedToken(address, "invite");
        Assert.NotEqual(first, second);
        var other = await Api.SignUp("Loja B");
        (await Api.Post($"/v1/users/invitations/{id}/resend", null, other)).Expect(404);
        (await Api.Delete("/v1/users/invitations/" + id, other)).Expect(404);
        (await Api.Get("/v1/auth/invitations/" + first)).Expect(404);
        (await Api.Get("/v1/auth/invitations/" + second)).Expect(200);
        (await Api.Delete("/v1/users/invitations/" + id, o)).Expect(204);
        (await Api.Get("/v1/auth/invitations/" + second)).Expect(404);
        var body = (await Api.Post($"/v1/users/invitations/{id}/resend", new RawJson("null"), o)).Problem(409, "conflict");
        Assert.Equal("Este convite já foi revogado.", body.S("detail"));
        (await Api.Post("/v1/users/invitations", new { email = "x@e2e.test", roleIds = Array.Empty<string>() }, o)).Invalid("roleIds");
        (await Api.Post("/v1/users/invitations", new { email = "x@e2e.test", roleIds = new[] { Values.UuidV7() } }, o))
            .Problem(422, "invalid_reference");
        (await Api.Post("/v1/users/invitations", new { email = o.Email, roleIds = new[] { await Api.RoleId(o, "admin") } }, o))
            .Problem(409, "duplicate");
    }

    [Fact]
    public async Task PermissionsComeFromTheRoles()
    {
        var owner = await Api.SignUp("Loja A");
        var sl = await Api.Member(owner, "seller");
        (await Api.Get("/v1/colors", sl)).Expect(200);
        (await Api.Post("/v1/colors", new { name = "blue", rgb = "#00f" }, sl)).Problem(403, "forbidden");
        (await Api.Get("/v1/colors/trash", sl)).Expect(403);
        (await Api.Get("/v1/users", sl)).Expect(403);
        (await Api.Post("/v1/roles", new { code = "x", name = "x" }, sl)).Expect(403);
        var permissions = (await Api.Get("/v1/auth/me", sl)).Expect(200)["permissions"]!.AsArray().Select(p => (string)p!).ToList();
        Assert.Contains("colors.read", permissions);
        Assert.DoesNotContain("colors.create", permissions);
        // A custom role applies at once (the access cache is invalidated on every change)
        var editor = (await Api.Post("/v1/roles", new
        {
            code = "color_editor", name = "Editor de cores", permissionCodes = new[] { "colors.read", "colors.create", "colors.read" },
        }, owner)).Expect(201).S("id");
        var role = (await Api.Get("/v1/roles/" + editor, owner)).Expect(200);
        Assert.Equal("""["colors.create","colors.read"]""", role["permissionCodes"]!.ToJsonString());
        Assert.Equal("false", role.S("isSystem"));
        (await Api.Post("/v1/roles", new { code = "bad", name = "Bad", permissionCodes = new[] { "nope.read" } }, owner)).Invalid("permissionCodes");
        (await Api.Post("/v1/roles", new { code = "Bad Code", name = "Bad" }, owner)).Invalid("code");
        var member = await Api.MemberId(owner, sl.Email);
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { await Api.RoleId(owner, "seller"), editor }, status = "active" }, owner))
            .Expect(200);
        var combined = (await Api.Get("/v1/auth/me", sl)).Expect(200);
        Assert.Equal("""["color_editor","seller"]""", combined["roles"]!.ToJsonString());
        Assert.Single(combined["permissions"]!.AsArray(), p => (string?)p == "colors.read");
        (await Api.Post("/v1/colors", new { name = "blue", rgb = "#00f" }, sl)).Expect(201);
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { await Api.RoleId(owner, "seller") }, status = "active" }, owner))
            .Expect(200);
        (await Api.Post("/v1/colors", new { name = "red", rgb = "#f00" }, sl)).Problem(403, "forbidden");
    }

    [Fact]
    public async Task SystemRolesAreProtected()
    {
        var o = await Api.SignUp("Loja A");
        Assert.Equal(["admin", "finance", "manager", "owner", "seller", "stock_keeper", "technician"],
            (await Api.Get("/v1/roles?sort=code", o)).Expect(200).All("code"));
        var seller = await Api.RoleId(o, "seller");
        (await Api.Delete("/v1/roles/" + seller, o)).Problem(409, "cannot_delete");
        var ownerRole = await Api.RoleId(o, "owner");
        (await Api.Put("/v1/roles/" + ownerRole, new { code = "owner", name = "Dono", permissionCodes = Array.Empty<string>() }, o))
            .Problem(409, "conflict");
        (await Api.Put("/v1/roles/" + seller, new { code = "vendedor", name = "Vendedor" }, o)).Invalid("code");
        // isSystem stays as it was
        (await Api.Put("/v1/roles/" + seller, new { code = "seller", name = "Vendas", isSystem = false, permissionCodes = new[] { "sales.read" } }, o))
            .Expect(204);
        Assert.Equal("true", (await Api.Get("/v1/roles/" + seller, o)).Expect(200).S("isSystem"));
        var modules = (await Api.Get("/v1/permissions", o)).Expect(200);
        Assert.Contains("catalog", modules.All("module"));
        Assert.Equal(173, modules.AsArray().Sum(m => m!["permissions"]!.AsArray().Count));
        Assert.DoesNotContain("users.delete", modules.AsArray().SelectMany(m => m!["permissions"]!.AsArray().Select(p => (string?)p!["code"])));
    }

    [Fact]
    public async Task TheCompanyNeverLosesItsLastOwner()
    {
        var o = await Api.SignUp("Loja A");
        var member = await Api.MemberId(o, o.Email);
        var admin = await Api.RoleId(o, "admin");
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { admin }, status = "active" }, o)).Problem(409, "last_owner");
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { await Api.RoleId(o, "owner") }, status = "suspended" }, o))
            .Problem(409, "last_owner");
        // Only an owner gives the owner role
        var manager = await Api.Member(o, "admin");
        var seller = await Api.Member(o, "seller");
        var sellerMember = await Api.MemberId(o, seller.Email);
        var ownerRole = await Api.RoleId(o, "owner");
        (await Api.Put("/v1/users/" + sellerMember, new { roleIds = new[] { ownerRole } }, manager)).Problem(403, "forbidden");
        (await Api.Put("/v1/users/" + sellerMember, new { roleIds = new[] { ownerRole } }, o)).Expect(200);
        // With two owners, one may step down
        (await Api.Put("/v1/users/" + member, new { roleIds = new[] { admin }, status = "active" }, o)).Expect(200);
    }

    [Fact]
    public async Task ASuspendedMemberLosesAccess()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var member = await Api.MemberId(owner, seller.Email);
        var roles = new[] { await Api.RoleId(owner, "seller") };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "suspended" }, owner)).Expect(200);
        (await Api.Get("/v1/colors", seller)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = seller.RefreshToken })).Expect(401);
        (await Api.Post("/v1/auth/signin", new { email = seller.Email, password = TestApi.Password })).Problem(403, "membership_inactive");
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "gone" }, owner)).Invalid("status");
    }

    [Fact]
    public async Task AMemberIsNeverDeletedOnlyBlocked()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var member = await Api.MemberId(o, seller.Email);
        (await Api.Delete("/v1/users/" + member, o)).Problem(405, "method_not_allowed");
        (await Api.Post($"/v1/users/{member}/restore", new RawJson("null"), o)).Problem(404, "not_found");
        var adminCodes = (await Api.Get("/v1/roles/" + await Api.RoleId(o, "admin"), o)).Expect(200)["permissionCodes"]!
            .AsArray().Select(c => (string?)c).ToList();
        Assert.Contains("users.update", adminCodes);
        Assert.DoesNotContain("users.delete", adminCodes);
        var roles = new[] { await Api.RoleId(o, "seller") };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "suspended" }, o)).Expect(200);
        (await Api.Get("/v1/colors", seller)).Problem(403, "membership_inactive");
        var approved = (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active" }, o)).Expect(200);
        Assert.Equal(["seller"], approved["roles"].All("code"));
        Assert.Equal(["create", "update", "update"], (await Api.Get($"/v1/users/{member}/revisions", o)).Expect(200).All("type"));
        (await Api.Get($"/v1/users/{Values.UuidV7()}/revisions", o)).Problem(404, "not_found");
        await Api.SignIn(seller.Email);
    }

    [Fact]
    public async Task OneUserWorksForTwoCompanies()
    {
        var a = await Api.SignUp("Loja A");
        var b = await Api.SignUp("Loja B");
        var token = await Api.Invite(b, a.Email, "admin");
        Assert.Equal("true", (await Api.Get("/v1/auth/invitations/" + token)).Expect(200).S("hasAccount"));
        // An existing account accepts signed in as that user (or with its password)
        var accept = $"/v1/auth/invitations/{token}/accept";
        (await Api.Post(accept, new { })).Problem(401, "invalid_credentials");
        var joined = (await Api.Post(accept, new { }, a)).Expect(200);
        Assert.Equal(b.CompanyId, joined.S("company.id"));
        Assert.Equal("""["admin"]""", joined["roles"]!.ToJsonString());
        var tenants = joined["companies"].All("tenantId");
        tenants.Sort(StringComparer.Ordinal);
        var expected = new List<string> { a.CompanyId, b.CompanyId };
        expected.Sort(StringComparer.Ordinal);
        Assert.Equal(expected, tenants);
        var bearer = "Bearer " + joined.S("accessToken");
        var switched = (await Api.Send(HttpMethod.Post, "/v1/auth/switch-tenant", new { tenantId = a.CompanyId }, null, "Authorization", bearer))
            .Expect(200);
        Assert.Equal(a.CompanyId, switched.S("company.id"));
        // The session before was ended by the switch: it makes no other one
        (await Api.Send(HttpMethod.Post, "/v1/auth/switch-tenant", new { tenantId = a.CompanyId }, null, "Authorization", bearer))
            .Problem(401, "token_invalid");
        (await Api.Send(HttpMethod.Post, "/v1/auth/switch-tenant", new { tenantId = Values.Cnpj() }, null, "Authorization",
            "Bearer " + switched.S("accessToken"))).Problem(403, "membership_inactive");
        Assert.Equal(b.CompanyId,
            (await Api.Post("/v1/auth/signin", new { email = a.Email, password = TestApi.Password, tenantId = b.CompanyId })).Expect(200).S("company.id"));
        // Without tenantId, the last one used
        Assert.Equal(b.CompanyId,
            (await Api.Post("/v1/auth/signin", new { email = a.Email, password = TestApi.Password })).Expect(200).S("company.id"));
    }

    [Fact]
    public async Task MembershipProjectionMatchesDetailAfterRoleRemoval()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        var id = await Api.MemberId(owner, seller.Email);
        var sellerId = await Api.RoleId(owner, "seller");
        var adminId = await Api.RoleId(owner, "admin");
        var store = (await Api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        foreach (var roles in new[] { new[] { sellerId, adminId }, new[] { sellerId } })
        {
            string[] stores = roles.Length == 2 ? [store] : [];
            var saved = (await Api.Put("/v1/users/" + id, new
            {
                roleIds = roles, status = "active", storeIds = stores, commissionPercent = "12.5"
            }, owner)).Expect(200);
            var list = (await Api.Get("/v1/users", owner)).Expect(200).AsArray();
            var item = list.Single(row => row.S("id") == id)!;
            var detail = (await Api.Get("/v1/users/" + id, owner)).Expect(200);
            Assert.Equal(detail.ToJsonString(), saved.ToJsonString());
            Assert.Equal(stores, saved["storeIds"]!.AsArray().Select(node => node!.ToString()).ToArray());
            Assert.Equal("12.5000", saved.S("commissionPercent"));
            Assert.Equal(detail.ToJsonString(), item.ToJsonString());
            Assert.Equal(roles.Order(), detail["roles"].All("id").Order());
        }
        var other = await Api.SignUp("Loja B");
        (await Api.Get("/v1/users/" + id, other)).Expect(404);
        var foreignStore = (await Api.Get("/v1/stores", other)).Expect(200)[0].S("id");
        (await Api.Put("/v1/users/" + id, new { roleIds = new[] { sellerId }, storeIds = new[] { foreignStore } }, owner))
            .Problem(422, "invalid_reference");
    }

    [Fact]
    public async Task DecimalsAreStrings()
    {
        var o = await Api.SignUp("Loja A");
        var seller = await Api.Member(o, "seller");
        var member = await Api.MemberId(o, seller.Email);
        var roles = new[] { await Api.RoleId(o, "seller") };
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active", commissionPercent = "12.5" }, o)).Expect(200);
        Assert.Equal("12.5000", (await Api.Get("/v1/users/" + member, o)).Expect(200).S("commissionPercent"));
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, status = "active", commissionPercent = 7 }, o)).Expect(200);
        Assert.Equal("7.0000", (await Api.Get("/v1/users/" + member, o)).Expect(200).S("commissionPercent"));
        (await Api.Put("/v1/users/" + member, new { roleIds = roles, commissionPercent = "101" }, o)).Invalid("commissionPercent");
        Assert.Equal(2, (await Api.Get("/v1/users", o)).Expect(200).AsArray().Count);
    }

    [Fact]
    public async Task RegistersNeedTheirPermissions()
    {
        var owner = await Api.SignUp("Loja A");
        var seller = await Api.Member(owner, "seller");
        (await Api.Get("/v1/units", seller)).Expect(200);
        (await Api.Post("/v1/units", new { code = "DZ", description = "Dúzia" }, seller)).Problem(403, "forbidden");
        (await Api.Get("/v1/units/trash", seller)).Expect(403);
        (await Api.Get($"/v1/units/{Values.UuidV7()}/revisions", seller)).Expect(403);
    }
}
