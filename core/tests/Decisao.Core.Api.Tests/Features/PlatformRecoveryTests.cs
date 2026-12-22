using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class PlatformRecoveryTests(ApiFixture fixture)
{
    [Fact]
    public async Task RecoveryReplacesAuthenticatorAndRevokesSessionsOnlyAfterVerification()
    {
        var api = fixture.Api;
        var (op, _, secret, _) = await api.Operator();
        var recovery = op.Auth.S("recoveryCodes.0");
        Assert.Equal(11, recovery.Length);
        var signin = new { email = op.Email, password = TestApi.Password };
        var challenge = (await api.Post("/v1/platform/auth/signin", signin)).Expect(200).S("challenge");
        const string path = "/v1/platform/auth/recover";
        (await api.Post(path, new { challenge, code = "invalid" })).Problem(401, "invalid_code");
        var input = new { challenge, code = recovery.Replace("-", "").ToLowerInvariant() };
        var setup = (await api.Post(path, input)).Expect(200);
        Assert.Equal("setup", setup.S("step"));
        Assert.NotEqual(secret, setup.S("secret"));
        (await api.Post(path, input)).Problem(401, "token_invalid");
        (await api.Get("/v1/platform/auth/me", op)).Expect(200);
        var verify = new { challenge = setup.S("challenge"), code = Platform.Code(setup.S("secret"), Platform.Step(DateTime.UtcNow)) };
        var auth = (await api.Post("/v1/platform/auth/verify", verify)).Expect(200);
        Assert.Equal(11, auth.S("recoveryCodes.0").Length);
        Assert.NotEqual(recovery, auth.S("recoveryCodes.0"));
        (await api.Post("/v1/platform/auth/verify", verify)).Problem(401, "token_invalid");
        (await api.Get("/v1/platform/auth/me", op)).Problem(401, "token_invalid");
        (await api.Get("/v1/platform/auth/me", op with { AccessToken = auth.S("accessToken") })).Expect(200);
        var next = (await api.Post("/v1/platform/auth/signin", signin)).Expect(200);
        Assert.Equal("totp", next.S("step"));
        (await api.Post(path, new { challenge = next.S("challenge"), code = recovery })).Problem(401, "invalid_code");
    }
}
