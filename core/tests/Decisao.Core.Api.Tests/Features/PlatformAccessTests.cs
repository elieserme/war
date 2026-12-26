using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class PlatformAccessTests(ApiFixture fixture)
{
    [Fact]
    public async Task PasswordChangePreservesOnlyTheCurrentFamilyUntilSignout()
    {
        var api = fixture.Api;
        const string auth = "/v1/platform/auth";
        var (first, _, secret, step) = await api.Operator();
        var login = (await api.Post(auth + "/signin", new { email = first.Email, password = TestApi.Password })).Expect(200);
        var second = (await api.Post(auth + "/verify", new
        {
            challenge = login.S("challenge"), code = Platform.Code(secret, step + 1)
        })).Expect(200);

        // Rotation replaces the session row. Password changes must preserve the caller's family.
        var rotated = (await api.Post(auth + "/refresh", new { refreshToken = first.RefreshToken })).Expect(200);
        var current = first with { AccessToken = rotated.S("accessToken"), RefreshToken = rotated.S("refreshToken") };
        var other = first with { AccessToken = second.S("accessToken") };
        (await api.Get(auth + "/me", other)).Expect(200);
        (await api.Put(auth + "/password", new
        {
            currentPassword = TestApi.Password, newPassword = TestApi.Password + "2"
        }, current)).Expect(204);
        (await api.Get(auth + "/me", other)).Problem(401, "token_invalid");
        (await api.Post(auth + "/refresh", new { refreshToken = second.S("refreshToken") })).Problem(401, "token_invalid");
        (await api.Get(auth + "/me", current)).Expect(200);

        var token = new { refreshToken = current.RefreshToken };
        (await api.Post(auth + "/signout", token)).Expect(204);
        (await api.Post(auth + "/signout", token)).Expect(204);
        (await api.Get(auth + "/me", current)).Problem(401, "token_invalid");
        (await api.Post(auth + "/refresh", token)).Problem(401, "token_invalid");
    }

    [Fact]
    public async Task ResetRevokesAccessAndLeavesBothAuditViewsUsable()
    {
        var api = fixture.Api;
        var (op, _, _, _) = await api.Operator();
        var (other, id, secret, step) = await api.Operator();
        var login = new { email = other.Email, password = TestApi.Password };
        const string auth = "/v1/platform/auth/";
        var challenge = (await api.Post(auth + "signin", login)).Expect(200).S("challenge");
        const string reset = auth + "reset-factor";
        const string reason = "Troca de aparelho";
        (await api.Post(reset, new { email = op.Email, reason }, op)).Problem(409, "self");
        (await api.Post(reset, new { email = other.Email, reason = " " }, op)).Invalid("reason");
        (await api.Post(reset, new { email = other.Email.ToUpperInvariant(), reason }, op)).Expect(204);
        (await api.Get(auth + "me", other)).Problem(401, "token_invalid");
        (await api.Post(auth + "verify", new { challenge, code = Platform.Code(secret, step + 1) })).Expect(401);
        Assert.Equal("setup", (await api.Post(auth + "signin", login)).Expect(200).S("step"));

        var legacy = (await api.Get("/v1/platform/audit?targetType=account&targetId=" + id, op)).Expect(200);
        Assert.Equal("mfa.reset", legacy.S("0.action"));
        var path = "/v1/platform/access-audit?accountEmail=" + Uri.EscapeDataString(other.Email);
        var filter = path + "&action=mfa.reset&actorEmail=";
        var match = (await api.Get(filter + Uri.EscapeDataString(op.Email), op)).Expect(200);
        Assert.Single(match["items"]!.AsArray());
        Assert.Equal(reason, match.S("items.0.reason"));
        Assert.Equal(op.Email, match.S("items.0.actorEmail"));
        Assert.Empty((await api.Get(filter + Uri.EscapeDataString(other.Email), op)).Expect(200)["items"]!.AsArray());
        var first = (await api.Get(path + "&size=1", op)).Expect(200);
        Assert.Equal("mfa.reset", first.S("items.0.action"));
        var next = (await api.Get(path + "&size=1&after=" + first.S("next"), op)).Expect(200);
        Assert.Equal(other.Email, next.S("items.0.accountEmail"));
        Assert.NotEqual(first.S("items.0.id"), next.S("items.0.id"));
        (await api.Get(path + "&after=invalid", op)).Invalid("after");
        (await api.Get(path + "&size=101", op)).Invalid("size");
    }
}
