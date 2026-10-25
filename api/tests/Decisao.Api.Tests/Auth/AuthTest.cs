using System.Text.Json.Nodes;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Auth;

// Signup, signin, tokens, sessions and passwords (02 §5, 04 §3)
public sealed class AuthTest(ApiFactory factory) : ApiTest(factory)
{
    [Fact]
    public async Task SignupCreatesTheCompanyWithItsOwner()
    {
        var email = Api.Email("dona");
        var cnpj = Api.Cnpj();
        var body = (await Api.Post("/v1/auth/signup", Api.SignupBody(email, cnpj, "Loja A"))).Expect(201);
        Assert.NotNull(body["accessToken"]);
        Assert.NotNull(body["refreshToken"]);
        Assert.Equal(["owner"], Strings(body["roles"]));
        Assert.Equal(["*"], Strings(body["permissions"]));
        Assert.Equal(cnpj, body["company"]!["id"]!.GetValue<string>());
        Assert.Equal(cnpj, body["company"]!["cnpj"]!.GetValue<string>());
        Assert.Null(body["company"]!["logoUrl"]);
        Assert.Equal(email, body["user"]!["email"]!.GetValue<string>());
        Assert.Null(body["user"]!["avatarUrl"]);
        Assert.Equal(cnpj, body["companies"]![0]!["tenantId"]!.GetValue<string>());
        await Api.MailedToken(email, "welcome");
    }

    // CNPJs of digits only keep working next to the alphanumeric ones
    [Fact]
    public async Task SignupTakesANumericCnpj()
    {
        var cnpj = Api.NumericCnpj();
        var body = (await Api.Post("/v1/auth/signup", Api.SignupBody(Api.Email("dona"), cnpj, "Loja Numérica"))).Expect(201);
        Assert.Equal(cnpj, body["company"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task SignupRefusesInvalidDataAndExistingCompanyOrEmail()
    {
        (await Api.Post("/v1/auth/signup", new
        {
            user = new { name = "X", email = "bad", password = "short", acceptTerms = false },
            company = new { cnpj = "11111111111111", legalName = "X", tradeName = "X" },
        })).Problem(422, "validation_error");
        var owner = await Api.Signup("Loja A");
        (await Api.Post("/v1/auth/signup", Api.SignupBody(Api.Email("outra"), owner.CompanyId, "Outra"))).Problem(409, "company_already_registered");
        (await Api.Post("/v1/auth/signup", Api.SignupBody(owner.Email, Api.Cnpj(), "Outra"))).Problem(409, "email_already_registered");
    }

    [Fact]
    public async Task SigninChecksTheCredentials()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = "Errada123" })).Problem(401, "invalid_credentials");
        (await Api.Post("/v1/auth/signin", new { email = Api.Email("ninguem"), password = Api.Password })).Problem(401, "invalid_credentials");
        // The e-mail is compared in lower case
        var session = await Api.Signin(owner.Email.ToUpperInvariant(), Api.Password);
        var me = (await Api.Get("/v1/auth/me", session)).Expect(200);
        Assert.Equal(owner.Email, me["user"]!["email"]!.GetValue<string>());
        Assert.Equal("Loja A", me["company"]!["tradeName"]!.GetValue<string>());
        Assert.Equal(["owner"], Strings(me["roles"]));
    }

    [Fact]
    public async Task ProtectedRoutesNeedAValidToken()
    {
        (await Api.Get("/v1/colors")).Problem(401, "unauthorized");
        (await Api.Send(HttpMethod.Get, "/v1/colors", token: "not.a.jwt")).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task RefreshRotatesAndReuseEndsTheSession()
    {
        var owner = await Api.Signup("Loja A");
        var rotated = (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200)["refreshToken"]!.GetValue<string>();
        Assert.NotEqual(owner.RefreshToken, rotated);
        // Presenting the old token again revokes the whole family, the newest token too
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = rotated })).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task SignoutRevokesTheRefreshToken()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Post("/v1/auth/signout", new { refreshToken = owner.RefreshToken }, owner)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task SessionsCanBeListedAndEnded()
    {
        var owner = await Api.Signup("Loja A");
        var other = await Api.Signin(owner.Email, Api.Password);
        var sessions = (await Api.Get("/v1/auth/sessions", owner)).Expect(200).AsArray();
        Assert.Contains(sessions, s => s!["current"]!.GetValue<bool>());
        var otherFamily = sessions.First(s => !s!["current"]!.GetValue<bool>())!["familyId"]!.GetValue<string>();
        (await Api.Delete("/v1/auth/sessions/" + otherFamily, owner)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Expect(401);
        (await Api.Delete("/v1/auth/sessions/" + Guid.NewGuid(), owner)).Problem(404, "not_found");
    }

    [Fact]
    public async Task ChangePasswordEndsTheOtherSessions()
    {
        var owner = await Api.Signup("Loja A");
        var other = await Api.Signin(owner.Email, Api.Password);
        (await Api.Post("/v1/auth/change-password", new { currentPassword = "Errada123", newPassword = "Nova@Senha2026" }, owner))
            .Problem(422, "validation_error");
        (await Api.Post("/v1/auth/change-password", new { currentPassword = Api.Password, newPassword = "Nova@Senha2026" }, owner)).Expect(204);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Expect(401);
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200);
        await Api.Signin(owner.Email, "Nova@Senha2026");
    }

    [Fact]
    public async Task RecoverAndResetThePassword()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Post("/v1/auth/recover-password", new { email = Api.Email("ninguem") })).Expect(202);
        (await Api.Post("/v1/auth/recover-password", new { email = owner.Email })).Expect(202);
        var token = await Api.MailedToken(owner.Email, "reset_password");
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "123" })).Expect(422);
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "Outra@Senha2026" })).Expect(204);
        // Single use
        (await Api.Post("/v1/auth/reset-password", new { token, newPassword = "Outra@Senha2026" })).Expect(422);
        // A reset ends every session
        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(401);
        await Api.Signin(owner.Email, "Outra@Senha2026");
    }

    [Fact]
    public async Task FiveWrongPasswordsLockTheAccount()
    {
        var owner = await Api.Signup("Loja A");
        for (var i = 0; i < 5; i++)
        {
            (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = "Errada123" })).Problem(401, "invalid_credentials");
        }
        (await Api.Post("/v1/auth/signin", new { email = owner.Email, password = Api.Password })).Problem(401, "account_locked");
    }

    [Fact]
    public async Task MeCanBeUpdated()
    {
        var owner = await Api.Signup("Loja A");
        (await Api.Put("/v1/auth/me", new { name = "Maria Souza", phone = "11988887777", locale = "pt-BR" }, owner)).Expect(200);
        var me = (await Api.Get("/v1/auth/me", owner)).Expect(200);
        Assert.Equal("Maria Souza", me["user"]!["name"]!.GetValue<string>());
        Assert.Equal("11988887777", me["user"]!["phone"]!.GetValue<string>());
        Assert.DoesNotContain("colors.read", Strings(me["permissions"]));
    }
}
