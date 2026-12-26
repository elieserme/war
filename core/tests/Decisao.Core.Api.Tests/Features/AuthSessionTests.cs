using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class AuthSessionTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task ReuseRevokesOnlyTheRotatedFamily()
    {
        var owner = await Api.SignUp("Loja A");
        var second = await Api.SignIn(owner.Email);
        var rotated = (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200);

        (await Api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/refresh", new { refreshToken = rotated.S("refreshToken") })).Problem(401, "token_invalid");
        var sessions = (await Api.Get("/v1/auth/sessions", second)).Expect(200).AsArray();
        Assert.Equal("true", Assert.Single(sessions).S("current"));
        (await Api.Post("/v1/auth/refresh", new { refreshToken = second.RefreshToken })).Expect(200);
    }

    [Fact]
    public async Task DeniedCompanySwitchAndForeignSessionRemovalPreserveBothSessions()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var sessions = (await Api.Get("/v1/auth/sessions", other)).Expect(200).AsArray();
        var family = Assert.Single(sessions).S("familyId");

        (await Api.Post("/v1/auth/switch-tenant", new { tenantId = other.CompanyId }, owner))
            .Problem(403, "membership_inactive");
        (await Api.Delete("/v1/auth/sessions/" + family, owner)).Problem(404, "not_found");
        foreach (var session in new[] { owner, other })
        {
            var renewed = (await Api.Post("/v1/auth/refresh", new { refreshToken = session.RefreshToken })).Expect(200);
            Assert.Equal(session.CompanyId, renewed.S("company.id"));
        }
    }
}
