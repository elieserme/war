using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The fixes of the security review of the API, one test per finding</summary>
[Collection("api")]
public sealed class SecurityTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> Unit(Session o) => (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");

    private async Task<string> Warehouse(Session o) => (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    /// <summary>A product with 10 in the default warehouse at cost 4</summary>
    private async Task<string> Stocked(Session o, string sku, string price)
    {
        var id = await Api.Create(o, "/v1/products", new { sku, name = "Produto " + sku, unitId = await Unit(o), salePrice = price });
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = await Warehouse(o), reason = "initial", items = new[] { new { productId = id, quantity = "10", unitCost = "4" } },
        }, o)).Expect(201);
        return id;
    }

    private async Task<object> Quote(Session o, string product) =>
        new { storeId = await Store(o), items = new[] { new { productId = product, quantity = "1" } } };

    /// <summary>A member with a role made of these permissions</summary>
    private async Task<Session> MemberWith(Session o, string code, params string[] permissions)
    {
        (await Api.Post("/v1/roles", new { code, name = "Papel " + code, permissionCodes = permissions }, o)).Expect(201);
        return await Api.Member(o, code);
    }

    [Fact]
    public async Task ASignedOutSessionDoesNotSwitchCompany()
    {
        var o = await Api.SignUp("Loja Switch");
        (await Api.Post("/v1/auth/signout", new { refreshToken = o.RefreshToken }, o)).Expect(204);
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = o.CompanyId }, o)).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task AnOwnerDoesNotResetTheSecondFactorOfAUserOfAnotherCompany()
    {
        var (a, b) = (await Api.SignUp("Loja A"), await Api.SignUp("Loja B"));
        var secret = (await Api.Post("/v1/auth/mfa/setup", null, a)).Expect(200).S("secret");
        (await Api.Post("/v1/auth/mfa/enable", new { code = Platform.Code(secret, Platform.Step(DateTime.UtcNow)) }, a)).Expect(200);
        var token = await Api.Invite(b, a.Email, "seller");
        (await Api.Post($"/v1/auth/invitations/{token}/accept", new { }, a)).Expect(200);
        (await Api.Post($"/v1/users/{await Api.MemberId(b, a.Email)}/reset-mfa", null, b)).Problem(403, "multi_company_user");
        Assert.True((bool)(await Api.Get("/v1/auth/mfa", a)).Expect(200)["enabled"]!);
    }

    [Fact]
    public async Task WhoIsNotAnOwnerDoesNotGiveWhatTheyDoNotHoldNorChangeAnOwner()
    {
        var o = await Api.SignUp("Loja RBAC");
        var manager = await MemberWith(o, "limited_mgr", "roles.read", "roles.create", "roles.update", "users.read", "users.update",
            "users.invite");
        // A role with a permission the caller does not hold
        (await Api.Post("/v1/roles", new { code = "escalated", name = "Escalada", permissionCodes = new[] { "billing.manage" } }, manager))
            .Expect(403);
        Assert.Equal("sub_role", (await Api.Post("/v1/roles",
            new { code = "sub_role", name = "Sub Role", permissionCodes = new[] { "users.read" } }, manager)).Expect(201).S("code"));
        // The role admin holds more than the caller: not given to a member nor to an invitation
        var admin = await Api.RoleId(o, "admin");
        var seller = await Api.Member(o, "seller");
        (await Api.Put($"/v1/users/{await Api.MemberId(o, seller.Email)}", new { roleIds = new[] { admin }, status = "active" }, manager))
            .Expect(403);
        (await Api.Post("/v1/users/invitations", new { email = Values.Email("novoadmin"), roleIds = new[] { admin } }, manager)).Expect(403);
        // An owner is not suspended nor changed, even with another owner there
        var second = await Api.MemberId(o, (await Api.Member(o, "owner")).Email);
        (await Api.Put($"/v1/users/{second}", new { roleIds = new[] { await Api.RoleId(o, "owner") }, status = "suspended" }, manager))
            .Expect(403);
        (await Api.Put($"/v1/users/{second}", new { roleIds = new[] { await Api.RoleId(o, "limited_mgr") }, status = "active" }, manager))
            .Expect(403);
    }

    [Fact]
    public async Task TheListsGuardTheirFiltersAndTheirSize()
    {
        var o = await Api.SignUp("Loja Core Guard");
        var seller = await Api.Member(o, "seller");
        (await Api.Get("/v1/products?size=501", o)).Problem(400, "bad_request");
        (await Api.Get("/v1/products?size=500", o)).Expect(200);
        // A field not shown is never a filter nor an order
        (await Api.Get("/v1/products?imagePath:eq=x", o)).Expect(400);
        (await Api.Get("/v1/products?sort=imagePath", o)).Expect(400);
        // Without products.view_cost, the costs neither
        (await Api.Get("/v1/products?costPrice:gte=0", seller)).Expect(400);
        (await Api.Get("/v1/products?sort=costPrice", seller)).Expect(400);
        (await Api.Get("/v1/products?sort=averageCost", seller)).Expect(400);
        (await Api.Get("/v1/products?costPrice:gte=0&sort=costPrice", o)).Expect(200);
        (await Api.Post("/v1/auth/mfa/enable", new { }, o)).Invalid("code");
        // A suspended member reads nothing
        (await Api.Put($"/v1/users/{await Api.MemberId(o, seller.Email)}",
            new { roleIds = new[] { await Api.RoleId(o, "seller") }, status = "suspended" }, o)).Expect(200);
        (await Api.Get("/v1/cash-sessions", seller)).Problem(403, "membership_inactive");
        (await Api.Get("/v1/sync/devices", seller)).Problem(403, "membership_inactive");
    }

    /// <summary>A payment smaller than the invoice does not pay it; an old signature and a data.id that is not a number are refused</summary>
    [Fact]
    public async Task AnUnderpaymentDoesNotSettleAndTheWebhookIsStrict()
    {
        await using var mp = await FakeMercadoPago.Start();
        await using var api = await mp.Api(fixture);
        var o = await api.SignUp("Loja Billing Guard");
        var end = (await api.Get("/v1/billing/subscription", o)).Expect(200).Instant("trialEndsAt");
        await api.Cycle(o.CompanyId, end.AddDays(-5).AddHours(1));
        var invoice = (await api.Get("/v1/billing/invoices", o)).Expect(200).S("0.id");
        // An approved payment of 10.00 for an invoice of 79.90
        mp.Pay("9901", invoice, "approved", "10.00", "pix", "bank_transfer");
        (await FakeMercadoPago.Notify(api, "88001", "9901", FakeMercadoPago.Secret)).Expect(200);
        Assert.Equal("open", (await api.Get("/v1/billing/invoices", o)).Expect(200).S("0.status"));
        // A signature older than 5 minutes
        Task<Reply> Signed(string payment, DateTimeOffset at)
        {
            var request = "req-" + Values.Unique();
            var body = new RawJson($$$"""{"id":88002,"type":"payment","action":"payment.updated","data":{"id":"{{{payment}}}"}}""");
            return api.Send(HttpMethod.Post, $"/v1/billing/mercadopago/webhook?data.id={payment}&type=payment", body, null, "x-request-id", request,
                "x-signature", FakeMercadoPago.SignWebhook(FakeMercadoPago.Secret, request, payment, at.ToUnixTimeSeconds()));
        }
        (await Signed("9901", DateTimeOffset.UtcNow.AddMinutes(-10))).Problem(401, "invalid_signature");
        // A data.id that is a path
        (await Signed("../users/me", DateTimeOffset.UtcNow)).Problem(400, "bad_request");
    }

    [Fact]
    public async Task ACsvDoesNotCarryAFormula()
    {
        var o = await Api.SignUp("Loja CSV");
        await Api.Create(o, "/v1/products", new { sku = "FORM1", name = "=cmd|' /C calc'!A0", unitId = await Unit(o), salePrice = "10.00" });
        var reply = await Api.Get("/v1/reports/price-list?format=csv", o);
        Assert.Equal(200, reply.Status);
        Assert.Contains("'=cmd|", reply.Text);
    }

    [Fact]
    public async Task TheCountTheHistoryAndTheTrashShowOnlyTheCallersOwn()
    {
        var o = await Api.SignUp("Loja Visibilidade");
        var other = await Api.SignUp("Empresa Alheia");
        var seller = await MemberWith(o, "scoped_seller", "products.read", "stores.read", "sales.read", "sales.create", "sales.delete",
            "sales.trash", "sales.audit");
        var product = await Stocked(o, "VIS1", "50.00");
        var owners = await Api.Create(o, "/v1/sales-orders", await Quote(o, product));
        var deleted = await Api.Create(o, "/v1/sales-orders", await Quote(o, product));
        (await Api.Delete($"/v1/sales-orders/{deleted}", o)).Expect(204);
        var mine = await Api.Create(seller, "/v1/sales-orders", await Quote(seller, product));
        Assert.Equal("1", (await Api.Get("/v1/sales-orders/count", seller)).Expect(200).ToJsonString());
        Assert.Equal("2", (await Api.Get("/v1/sales-orders/count", o)).Expect(200).ToJsonString());
        (await Api.Get($"/v1/sales-orders/{owners}/revisions", seller)).Expect(404);
        (await Api.Get($"/v1/sales-orders/{mine}/revisions", seller)).Expect(200);
        Assert.Empty((await Api.Get("/v1/sales-orders/trash", seller)).Expect(200).AsArray());
        Assert.Single((await Api.Get("/v1/sales-orders/trash", o)).Expect(200).AsArray());
        (await Api.Post($"/v1/sales-orders/trash/{deleted}/restore", null, seller)).Expect(404);
        // A newer hidden deletion must neither consume a page slot nor inflate the total.
        (await Api.Delete($"/v1/sales-orders/{mine}", seller)).Expect(204);
        (await Api.Delete($"/v1/sales-orders/{owners}", o)).Expect(204);
        var page = await Api.Get("/v1/sales-orders/trash?page=0&size=1", seller);
        Assert.Equal([mine], page.Expect(200).All("data.id"));
        Assert.Equal("1", page.Header("X-Total-Count"));
        Assert.Empty((await Api.Get("/v1/sales-orders/trash?page=1&size=1", seller)).Expect(200).AsArray());
        Assert.Equal([owners, mine, deleted], (await Api.Get("/v1/sales-orders/trash", o)).Expect(200).All("data.id"));
        // The name of a user of another company is not told by a report
        var report = (await Api.Get($"/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-12-31&sellerId={other.Auth.S("user.id")}", o))
            .Expect(200);
        Assert.DoesNotContain(other.Auth.S("user.name"), report["filters"]!.ToJsonString());
    }

    [Fact]
    public async Task TwoReversalsOfAMovementAtOnceReverseItOnce()
    {
        var o = await Api.SignUp("Loja Estorno Concorrente");
        var product = await Stocked(o, "REV1", "20.00");
        var movement = (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = await Warehouse(o), reason = "adjustment",
            items = new[] { new { productId = product, direction = "in", quantity = "5", unitCost = "4" } },
        }, o)).Expect(201).S("movements.0.id");
        var statuses = (await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Api.Post($"/v1/stock/movements/{movement}/reverse", null, o))))
            .Select(r => r.Status).Order().ToList();
        Assert.Equal([200, 409], statuses);
    }

    [Fact]
    public async Task TwoOppositeTransfersAtOnceDoNotDeadlock()
    {
        var o = await Api.SignUp("Loja Transfer Concorrente");
        var a = await Warehouse(o);
        var b = await Api.Create(o, "/v1/warehouses", new { storeId = await Store(o), name = "Depósito B", code = "DEPB" });
        var product = await Stocked(o, "TRF1", "30.00");
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = b, reason = "initial", items = new[] { new { productId = product, quantity = "10", unitCost = "4" } },
        }, o)).Expect(201);
        async Task<string> Transfer(string from, string to) => await Api.Create(o, "/v1/stock/transfers",
            new { fromWarehouseId = from, toWarehouseId = to, items = new[] { new { productId = product, quantity = "2" } } });
        var ids = new[] { await Transfer(a, b), await Transfer(b, a) };
        var replies = await Task.WhenAll(ids.Select(id => Api.Post($"/v1/stock/transfers/{id}/complete", null, o)));
        Assert.All(replies, r => r.Expect(200));
    }

    [Fact]
    public async Task EveryAnswerCarriesTheSecurityHeaders()
    {
        var reply = await Api.Post("/v1/auth/signin", new { email = "nobody@example.com", password = "wrong" });
        Assert.Equal("nosniff", reply.Header("X-Content-Type-Options"));
        Assert.Equal("DENY", reply.Header("X-Frame-Options"));
        Assert.Equal("no-referrer", reply.Header("Referrer-Policy"));
        Assert.Equal("no-store", reply.Header("Cache-Control"));
    }
}
