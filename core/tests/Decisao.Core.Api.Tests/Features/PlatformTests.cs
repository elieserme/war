using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The platform of the operators (docs/10): its sign-in with TOTP, the blocks, the accounts, the audit</summary>
[Collection("api")]
public sealed class PlatformTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task AnOperatorSignsInWithTOTP()
    {
        var (op, _, secret, step) = await Api.Operator();
        var me = (await Api.Get("/v1/platform/auth/me", op)).Expect(200);
        Assert.Equal(op.Email, me.S("email"));
        Assert.Equal("true", me.S("mfaEnabled"));
        // Next time: the step is the code, no new secret
        var signin = new { email = op.Email, password = TestApi.Password };
        var again = (await Api.Post("/v1/platform/auth/signin", signin)).Expect(200);
        Assert.Equal("totp", again.S("step"));
        Assert.Equal("null", again.S("secret"));
        // The code of the step already used is refused; the next step is taken
        (await Api.Post("/v1/platform/auth/verify", new { challenge = again.S("challenge"), code = Platform.Code(secret, step) })).Problem(401, "invalid_code");
        (await Api.Post("/v1/platform/auth/verify", new { challenge = again.S("challenge"), code = Platform.Code(secret, step + 1) })).Expect(200);
        // Wrong password
        (await Api.Post("/v1/platform/auth/signin", new { email = op.Email, password = "errada" })).Problem(401, "invalid_credentials");
        (await Api.Post("/v1/platform/auth/signin", new { email = "ninguem@e2e.test", password = "errada" })).Problem(401, "invalid_credentials");
        // A company token does not open the platform, nor a platform token a company
        var owner = await Api.SignUp("Loja P");
        (await Api.Get("/v1/platform/companies", owner)).Problem(401, "token_invalid");
        (await Api.Get("/v1/auth/me", op)).Problem(401, "token_invalid");
        // Nor does the challenge
        (await Api.Get("/v1/platform/auth/me", op with { AccessToken = again.S("challenge") })).Problem(401, "token_invalid");
        // Refresh rotates; used again it ends the session
        var refreshed = (await Api.Post("/v1/platform/auth/refresh", new { refreshToken = op.RefreshToken })).Expect(200);
        (await Api.Post("/v1/platform/auth/refresh", new { refreshToken = op.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Get("/v1/platform/auth/me", op with { AccessToken = refreshed.S("accessToken") })).Problem(401, "token_invalid");
        (await Api.Get("/v1/platform/companies", op with { AccessToken = refreshed.S("accessToken") })).Problem(401, "token_invalid");
        // Five failures in a row lock it (one above)
        var challenge = (await Api.Post("/v1/platform/auth/signin", signin)).Expect(200).S("challenge");
        for (var i = 0; i < 3; i++)
        {
            (await Api.Post("/v1/platform/auth/verify", new { challenge, code = "000000" })).Problem(401, "invalid_code");
        }
        (await Api.Post("/v1/platform/auth/verify", new { challenge, code = "000001" })).Problem(401, "invalid_code");
        (await Api.Post("/v1/platform/auth/signin", signin)).Problem(401, "account_locked");
    }

    [Fact]
    public async Task AnOperatorBlocksACompany()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja Bloqueada " + Values.Unique());
        var seller = await Api.Member(owner, "seller");
        var list = (await Api.Get("/v1/platform/companies?q=" + owner.CompanyId, op)).Expect(200);
        Assert.Equal(owner.CompanyId, list.S("0.id"));
        Assert.Equal(owner.Email, list.S("0.owners"));
        var detail = (await Api.Get("/v1/platform/companies/" + owner.CompanyId, op)).Expect(200);
        Assert.Equal(2, detail["users"]!.AsArray().Count);
        Assert.Equal("1", detail.S("stores"));
        var block = "/v1/platform/companies/" + owner.CompanyId + "/block";
        (await Api.Post(block, new { }, op)).Invalid("reason");
        var blocked = (await Api.Post(block, new { reason = "Fraude" }, op)).Expect(200);
        Assert.Equal("suspended", blocked.S("status"));
        Assert.Equal("Fraude", blocked.S("blockedReason"));
        (await Api.Get("/v1/colors", owner)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = seller.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = TestApi.Password })).Problem(403, "company_blocked");
        Assert.Equal("company.blocked",
            (await Api.Get("/v1/platform/audit?targetType=company&targetId=" + owner.CompanyId, op)).Expect(200).S("0.action"));
        (await Api.Post("/v1/platform/companies/" + owner.CompanyId + "/unblock", null, op)).Expect(200);
        var again = await Api.SignIn(owner.Email);
        (await Api.Get("/v1/auth/me", again)).Expect(200);
    }

    [Fact]
    public async Task AnOperatorBlocksAUserAccount()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja U");
        var q = Uri.EscapeDataString(owner.Email);
        Assert.Equal(owner.UserId(), (await Api.Get("/v1/platform/users?q=" + q, op)).Expect(200).S("0.id"));
        (await Api.Post("/v1/platform/users/" + owner.UserId() + "/block", new { reason = "Pedido do titular" }, op)).Expect(200);
        (await Api.Get("/v1/colors", owner)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = TestApi.Password })).Problem(403, "account_blocked");
        // A wrong password does not tell the account is blocked
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = "errada123" })).Problem(401, "invalid_credentials");
        Assert.Single((await Api.Get("/v1/platform/users?blocked=true&q=" + q, op)).Expect(200).AsArray());
        (await Api.Post("/v1/platform/users/" + owner.UserId() + "/unblock", null, op)).Expect(200);
        await Api.SignIn(owner.Email);
        // Signing out ends its sessions without blocking
        var detail = (await Api.Post("/v1/platform/users/" + owner.UserId() + "/signout", null, op)).Expect(200);
        Assert.Equal("0", detail.S("sessions"));
        Assert.Equal("null", detail.S("blockedAt"));
    }

    [Fact]
    public async Task OperatorsManageOperators()
    {
        var (op, opId, _, _) = await Api.Operator();
        var address = Values.Email("segundo");
        (await Api.Post("/v1/platform/accounts", new { email = address, name = "Segundo", password = "curta" }, op)).Invalid("password");
        var second = (await Api.Post("/v1/platform/accounts", new { email = address, name = "Segundo", password = TestApi.Password }, op)).Expect(201);
        (await Api.Post("/v1/platform/accounts", new { email = address, name = "Outro", password = TestApi.Password }, op)).Problem(409, "email_already_registered");
        var id = second.S("id");
        (await Api.Post("/v1/platform/accounts/" + opId + "/block", null, op)).Problem(409, "self");
        (await Api.Post("/v1/platform/accounts/" + id + "/block", null, op)).Expect(200);
        (await Api.Post("/v1/platform/auth/signin", new { email = address, password = TestApi.Password })).Problem(403, "account_blocked");
        (await Api.Post("/v1/platform/accounts/" + id + "/unblock", null, op)).Expect(200);
        Assert.Equal("Segunda", (await Api.Put("/v1/platform/accounts/" + id, new { name = "Segunda" }, op)).Expect(200).S("name"));
        var reset = (await Api.Post("/v1/platform/accounts/" + opId + "/reset-mfa", null, op)).Expect(200);
        Assert.Equal("false", reset.S("mfaEnabled"));
        // Its own session ended with the reset
        (await Api.Get("/v1/platform/auth/me", op)).Problem(401, "token_invalid");
        Assert.Equal("setup", (await Api.Post("/v1/platform/auth/signin", new { email = op.Email, password = TestApi.Password })).Expect(200).S("step"));
    }

    /// <summary>
    /// Behind Cloudflare the audit keeps the IP of the client (CF-Connecting-IP), not the one of
    /// the edge of Cloudflare that connected to the API; X-Forwarded-For is never read
    /// </summary>
    [Fact]
    public async Task TheAuditKeepsTheIPOfTheOperator()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja IP");
        var audit = "/v1/platform/audit?targetType=company&targetId=" + owner.CompanyId;
        (await Api.Send(HttpMethod.Post, "/v1/platform/companies/" + owner.CompanyId + "/block", new { reason = "Teste do IP" }, op,
            "CF-Connecting-IP", "203.0.113.7", "X-Forwarded-For", "198.51.100.9, 172.69.11.63")).Expect(200);
        var first = (await Api.Get(audit, op)).Expect(200);
        Assert.Equal("company.blocked", first.S("0.action"));
        Assert.Equal("203.0.113.7", first.S("0.ip"));
        (await Api.Send(HttpMethod.Post, "/v1/platform/companies/" + owner.CompanyId + "/unblock", new { }, op,
            "X-Forwarded-For", "198.51.100.9, 10.0.0.1")).Expect(200);
        Assert.NotEqual("198.51.100.9", (await Api.Get(audit, op)).Expect(200).S("0.ip"));
    }

    [Fact]
    public async Task CompanySearchFiltersRowsAndCountByEmailAndSubscription()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja Pesquisa");
        var email = Values.Email("contato");
        (await Api.Put("/v1/companies/current", new { legalName = "Loja Pesquisa Ltda", tradeName = "Loja Pesquisa", email }, owner)).Expect(200);

        var url = $"/v1/platform/companies?status=active&size=1&q={Uri.EscapeDataString(email)}&subscription=";
        var page = await Api.Get(url + "trialing", op);
        Assert.Equal([owner.CompanyId], page.Expect(200).All("id"));
        Assert.Equal("1", page.Header("X-Total-Count"));
        var empty = await Api.Get(url + "active", op);
        Assert.Empty(empty.Expect(200).AsArray());
        Assert.Equal("0", empty.Header("X-Total-Count"));
        (await Api.Get("/v1/platform/companies?partnerId=invalid", op)).Invalid("partnerId");
    }

    /// <summary>The company of the token: read with company.read, edited whole with company.update; the CNPJ never changes</summary>
    [Fact]
    public async Task TheCompanyIsReadAndEditedWithoutItsCNPJ()
    {
        var o = await Api.SignUp("Loja A");
        var company = (await Api.Get("/v1/companies/current", o)).Expect(200);
        var cnpj = company.S("cnpj");
        Assert.Equal("Loja A", company.S("tradeName"));
        var edited = (await Api.Put("/v1/companies/current", new
        {
            cnpj = "11222333000181", legalName = " Loja A Ltda ", tradeName = "Loja Nova", taxRegime = "lucro_presumido",
            email = " CONTATO@LOJA.COM.BR ", phone = "11999990000", zipCode = "01001000", street = "Praça da Sé",
            number = "1", district = "Sé", city = "São Paulo", cityIbgeCode = "3550308", state = "sp",
        }, o)).Expect(200);
        Assert.Equal(cnpj, edited.S("cnpj"));
        Assert.Equal("Loja A Ltda", edited.S("legalName"));
        Assert.Equal("Loja Nova", edited.S("tradeName"));
        Assert.Equal("lucro_presumido", edited.S("taxRegime"));
        Assert.Equal("contato@loja.com.br", edited.S("email"));
        Assert.Equal("SP", edited.S("state"));
        Assert.Equal("São Paulo", (await Api.Get("/v1/companies/current", o)).Expect(200).S("city"));
        // The whole registration: what is left out is emptied
        Assert.Equal("null", (await Api.Put("/v1/companies/current", new { legalName = "Loja A Ltda", tradeName = "Loja Nova" }, o)).Expect(200).S("city"));
        (await Api.Put("/v1/companies/current", new { legalName = " ", tradeName = "Loja" }, o)).Invalid("legalName");
        (await Api.Put("/v1/companies/current", new { legalName = "X", tradeName = "Y", taxRegime = "imposto" }, o)).Invalid("taxRegime");
        (await Api.Put("/v1/companies/current", new { legalName = "X", tradeName = "Y", email = "nope" }, o)).Invalid("email");
        (await Api.Put("/v1/companies/current", new { legalName = "X", tradeName = "Y", state = "SPP" }, o)).Invalid("state");
        // The name in the switcher follows the trade name
        Assert.Equal("Loja Nova", (await Api.Get("/v1/auth/me", o)).Expect(200).S("company.tradeName"));
        // Only who has company.update edits; company.read reads
        var seller = await Api.Member(o, "seller");
        (await Api.Put("/v1/companies/current", new { legalName = "X", tradeName = "Y" }, seller)).Problem(403, "forbidden");
        var manager = await Api.Member(o, "manager");
        Assert.Equal(cnpj, (await Api.Get("/v1/companies/current", manager)).Expect(200).S("cnpj"));
    }

    /// <summary>Behind Cloudflare the IP of a session is CF-Connecting-IP, when it is an IP; X-Forwarded-For is never read</summary>
    [Fact]
    public async Task TheSessionKeepsTheIPOfCloudflare()
    {
        var owner = await Api.SignUp("Loja A");
        async Task<string> IpOf(params string[] headers)
        {
            var auth = (await Api.Send(HttpMethod.Post, "/v1/auth/signin", new { email = owner.Email, password = TestApi.Password }, null, headers)).Expect(200);
            var sessions = (await Api.Get("/v1/auth/sessions", TestApi.SessionOf(auth, owner.Email))).Expect(200).AsArray();
            return sessions.First(s => s.S("current") == "true").S("ip");
        }
        Assert.Equal("203.0.113.7", await IpOf("CF-Connecting-IP", "203.0.113.7", "X-Forwarded-For", "198.51.100.9, 203.0.113.7"));
        Assert.NotEqual("198.51.100.9", await IpOf("X-Forwarded-For", "198.51.100.9, 10.0.0.1"));
        Assert.NotEqual("not-an-ip", await IpOf("CF-Connecting-IP", "not-an-ip"));
    }

    [Fact]
    public async Task AnUntrustedPeerCannotOverrideTheSessionAddress()
    {
        await using var api = await fixture.Start("CLOUDFLARE_PROXY_IP", "192.0.2.6");
        var owner = await api.SignUp("Loja IP");
        var auth = (await api.Send(HttpMethod.Post, "/v1/auth/signin",
            new { email = owner.Email, password = TestApi.Password }, null,
            "CF-Connecting-IP", "203.0.113.7")).Expect(200);
        var sessions = (await api.Get("/v1/auth/sessions", TestApi.SessionOf(auth, owner.Email))).Expect(200);
        Assert.Equal("192.0.2.5", sessions.AsArray().Single(s => s.S("current") == "true").S("ip"));
    }
}
