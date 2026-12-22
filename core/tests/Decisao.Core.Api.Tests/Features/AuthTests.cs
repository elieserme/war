using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class AuthTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task SignupCreatesTheCompanyWithItsOwner()
    {
        var address = Values.Email("dona");
        var id = Values.Cnpj();
        var body = (await Api.Post("/v1/auth/signup", Values.SignUpBody(address, id, "Loja A"))).Expect(201);
        Assert.False(string.IsNullOrEmpty((string?)body["accessToken"]));
        Assert.False(string.IsNullOrEmpty((string?)body["refreshToken"]));
        Assert.Equal("""["owner"]""", body["roles"]!.ToJsonString());
        Assert.Equal("""["*"]""", body["permissions"]!.ToJsonString());
        Assert.Equal(id, (string?)body["company"]!["id"]);
        Assert.Equal(id, (string?)body["company"]!["cnpj"]);
        Assert.Null(body["company"]!["logoUrl"]);
        Assert.Equal(address, (string?)body["user"]!["email"]);
        Assert.Null(body["user"]!["avatarUrl"]);
        Assert.Equal(id, (string?)body["companies"]![0]!["tenantId"]);
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from email_outbox where to_email = $1 and template = 'welcome'", address));
        // The seed of the company, in its rows
        Assert.Equal(7L, await Api.Scalar<long>("select count(*) from role where tenant_id = public.core_tenant($1)", id));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from warehouse where tenant_id = public.core_tenant($1) and code = 'D01'", id));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from audit_record where tenant_id = public.core_tenant($1) and entity_type = 'Membership'", id));
    }

    [Fact]
    public async Task SignupTakesANumericCnpj()
    {
        var id = Decisao.Core.Api.Infrastructure.Security.DocumentValidator.CnpjWithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString());
        var body = (await Api.Post("/v1/auth/signup", Values.SignUpBody(Values.Email("dona"), id, "Loja Numérica"))).Expect(201);
        Assert.Equal(id, (string?)body["company"]!["id"]);
    }

    [Fact]
    public async Task SignupRefusesInvalidDataAndExistingCompanyOrEmail()
    {
        var body = (await Api.Post("/v1/auth/signup", new
        {
            user = new { name = "X", email = "bad", password = "short", acceptTerms = false },
            company = new { cnpj = "11111111111111", legalName = "X", tradeName = "X" },
        })).Problem(422, "validation_error");
        Assert.NotNull(body["errors"]!["user.email"]);
        var owner = await Api.SignUp("Loja A");
        (await Api.Post("/v1/auth/signup", Values.SignUpBody(Values.Email("outra"), owner.CompanyId, "Outra")))
            .Problem(409, "company_already_registered");
        (await Api.Post("/v1/auth/signup", Values.SignUpBody(owner.Email, Values.Cnpj(), "Outra")))
            .Problem(409, "email_already_registered");
    }

    [Fact]
    public async Task SignupChecksTheRulesAfterTheShape()
    {
        var body = (await Api.Post("/v1/auth/signup", new
        {
            user = new { name = "X", email = Values.Email("x"), password = "short", acceptTerms = false },
            company = new { cnpj = "11111111111111", legalName = "X", tradeName = "X", taxRegime = "nope" },
        })).Problem(422, "validation_error");
        Assert.Equal("CNPJ inválido.", (string?)body["errors"]!["company.cnpj"]![0]);
        Assert.NotNull(body["errors"]!["user.acceptTerms"]);
        Assert.NotNull(body["errors"]!["user.password"]);
        Assert.NotNull(body["errors"]!["company.taxRegime"]);
        (await Api.Post("/v1/auth/signup", null)).Invalid("request");
    }

    [Fact]
    public async Task SigninChecksTheCredentials()
    {
        var owner = await Api.SignUp("Loja A");
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = "Errada123" })).Problem(401, "invalid_credentials");
        (await Api.Post("/v1/auth/signin", new { email = Values.Email("ninguem"), password = TestApi.Password })).Problem(401, "invalid_credentials");
        // The e-mail is compared in lower case
        var session = await Api.SignIn(owner.Email.ToUpperInvariant());
        Assert.Equal(owner.CompanyId, session.CompanyId);
        Assert.Equal("""["owner"]""", session.Auth["roles"]!.ToJsonString());
    }

    [Fact]
    public async Task FiveWrongPasswordsLockTheAccount()
    {
        var owner = await Api.SignUp("Loja A");
        for (var i = 0; i < 5; i++)
        {
            (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = "Errada123" })).Problem(401, "invalid_credentials");
        }
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = TestApi.Password })).Problem(401, "account_locked");
    }

    [Fact]
    public async Task RefreshRotatesAndReuseEndsTheSession()
    {
        var owner = await Api.SignUp("Loja A");
        var rotated = (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200).S("refreshToken");
        Assert.NotEqual(owner.RefreshToken, rotated);
        // Presenting the old token again revokes the whole family, the newest token too
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = rotated })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = "" })).Invalid("refreshToken");
    }

    [Fact]
    public async Task SignoutRevokesTheRefreshToken()
    {
        var owner = await Api.SignUp("Loja A");
        (await Api.Post("/v1/auth/signout", new { refreshToken = owner.RefreshToken }, owner)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Problem(401, "token_invalid");
        // Without a body: the session of the access token
        var other = await Api.SignIn(owner.Email);
        (await Api.Post("/v1/auth/signout", null, other)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task SessionsCanBeListedAndEnded()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignIn(owner.Email);
        var sessions = (await Api.Get("/v1/auth/sessions", owner)).Expect(200).AsArray();
        Assert.Single(sessions, s => s.S("current") == "true");
        var family = sessions.First(s => s.S("current") == "false").S("familyId");
        (await Api.Delete("/v1/auth/sessions/" + family, owner)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Expect(401);
        (await Api.Delete("/v1/auth/sessions/" + Values.UuidV7(), owner)).Problem(404, "not_found");
    }

    [Fact]
    public async Task ChangePasswordEndsTheOtherSessions()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignIn(owner.Email);
        (await Api.Post("/v1/auth/change-password", new { currentPassword = "Errada123", newPassword = "Nova@Senha2026" }, owner))
            .Invalid("currentPassword");
        (await Api.Post("/v1/auth/change-password", new { currentPassword = TestApi.Password, newPassword = "Nova@Senha2026" }, owner))
            .Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Expect(401);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200);
        await Api.SignIn(owner.Email, "Nova@Senha2026");
    }

    [Fact]
    public async Task RecoverAndResetThePassword()
    {
        var owner = await Api.SignUp("Loja A");
        (await Api.Post("/v1/auth/recover-password", new { email = Values.Email("ninguem") })).Expect(202);
        (await Api.Post("/v1/auth/recover-password", new { email = owner.Email })).Expect(202);
        var token = await Api.MailedToken(owner.Email, "reset_password");
        // One e-mail per account every two minutes: asked again, the same 202 and no other e-mail
        (await Api.Post("/v1/auth/recover-password", new { email = owner.Email })).Expect(202);
        Assert.Equal(1, await Api.Scalar<long>(
            "select count(*) from email_outbox where to_email = $1 and template = 'reset_password'", owner.Email.ToLowerInvariant()));
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "123" })).Invalid("newPassword");
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "Outra@Senha2026" })).Expect(204);
        // Single use
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "Outra@Senha2026" })).Invalid("token");
        // A reset ends every session
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(401);
        await Api.SignIn(owner.Email, "Outra@Senha2026");
    }

    [Fact]
    public async Task MeCanBeUpdated()
    {
        var owner = await Api.SignUp("Loja A");
        (await Api.Put("/v1/auth/me", new { name = "Maria Souza", phone = "11988887777", locale = "pt-BR" }, owner)).Expect(200);
        var me = (await Api.Get("/v1/auth/me", owner)).Expect(200);
        Assert.Equal("Maria Souza", me.S("user.name"));
        Assert.Equal("11988887777", me.S("user.phone"));
        Assert.Equal("""["*"]""", me["permissions"]!.ToJsonString());
        Assert.Equal(owner.CompanyId, me.S("company.cnpj"));
        Assert.NotNull(me["stores"]!.AsArray());
        (await Api.Put("/v1/auth/me", new { name = " " }, owner)).Invalid("name");
    }

    [Fact]
    public async Task SwitchTenantMovesTheSessionToAnotherCompany()
    {
        var a = await Api.SignUp("Loja A");
        var cnpj = Values.Cnpj();
        // The same user cannot sign up again; a company it has no access to is 403
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = cnpj }, a)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = "nope" }, a)).Problem(403, "membership_inactive");
        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = "" }, a)).Invalid("tenantId");
        var again = (await Api.Post("/v1/auth/switch-tenant", new { tenantId = a.CompanyId }, a)).Expect(200);
        Assert.Equal(a.CompanyId, again.S("company.id"));
        // The old session ended
        (await Api.Post("/v1/auth/refresh", new { refreshToken = a.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = again.S("refreshToken") })).Expect(200);
    }

    [Fact]
    public async Task AnUnknownInvitationIsNotFound()
    {
        (await Api.Get("/v1/auth/invitations/nope")).Problem(404, "not_found");
        (await Api.Post("/v1/auth/invitations/nope/accept", null)).Problem(404, "not_found");
    }
}
