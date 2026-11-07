using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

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
        Assert.Equal(7L, await Api.Scalar<long>("select count(*) from role where tenant_id = $1", id));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from warehouse where tenant_id = $1 and code = 'D01'", id));
        Assert.Equal(1L, await Api.Scalar<long>("select count(*) from audit_record where tenant_id = $1 and entity_type = 'Membership'", id));
    }

    [Fact]
    public async Task SignupTakesANumericCnpj()
    {
        var id = Decisao.Api.Common.Validation.Cnpj.WithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString());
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
}
