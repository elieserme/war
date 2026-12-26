using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>The sign in with Google and Apple (02 §5.7), with a fake provider (FakeIdp)</summary>
[Collection("api")]
public sealed class SocialTests(ApiFixture fixture)
{
    private Task<long> Mails(string address, string template) => fixture.Api.Scalar<long>(
        "select count(*) from email_outbox where to_email = $1 and template = $2", address.ToLowerInvariant(), template);

    private static object Social(string provider, string token) => new { provider, idToken = token };

    /// <summary>
    /// The first sign in with Google links the account by the e-mail Google checked, and tells the
    /// user; the account linked signs in after that. Tokens that do not check, and e-mails without
    /// an account, are refused
    /// </summary>
    [Fact]
    public async Task SignInWithGoogle()
    {
        await using var idp = await FakeIdp.Start();
        await using var api = await idp.Api(fixture);
        var owner = await api.SignUp("Loja Google");
        var auth = (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-1", owner.Email)))).Expect(200);
        Assert.Equal(owner.CompanyId, auth.S("company.id"));
        Assert.Equal(owner.Email, auth.S("user.email"));
        Assert.Equal(1, await Mails(owner.Email, "social_login_linked"));
        var session = TestApi.SessionOf(auth, owner.Email);
        var status = (await api.Get("/v1/auth/social", session)).Expect(200);
        Assert.Equal("true", status.S("enabled"));
        Assert.Equal("""["google","apple"]""", status["providers"]!.ToJsonString());
        Assert.Equal("google", status.S("identities.0.provider"));
        Assert.Equal(owner.Email, status.S("identities.0.email"));
        // Again: the account linked, the e-mail not needed
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-1", null)))).Expect(200);
        Assert.Equal(1, await Mails(owner.Email, "social_login_linked"));
        // Another Google account with the same e-mail does not take the user over
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-2", owner.Email))))
            .Problem(401, "social_account_not_found");
        // An e-mail Google did not check, an e-mail without an account
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-3", Values.Email("nova")))))
            .Problem(401, "social_account_not_found");
        var other = await api.SignUp("Loja Sem Verificar");
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-4", other.Email, ("email_verified", false)))))
            .Problem(401, "social_account_not_found");
        // Tokens that do not check: another audience, another issuer, expired, another key, a nonce
        // that is not the one sent
        await using var stranger = await FakeIdp.Start();
        foreach (var token in new[]
                 {
                     idp.Token("google", "g-1", owner.Email, ("aud", "someone-else")),
                     idp.Token("google", "g-1", owner.Email, ("iss", "https://appleid.apple.com")),
                     idp.Token("google", "g-1", owner.Email, ("exp", DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds())),
                     idp.Token("google", "g-1", owner.Email, ("nonce", "abc")),
                     stranger.Token("google", "g-1", owner.Email),
                     "not-a-token",
                 })
        {
            (await api.Post("/v1/auth/social", new { provider = "google", idToken = token, nonce = "xyz" }))
                .Problem(401, "invalid_social_token");
        }
        // The nonce sent, as is or as its SHA-256 (Apple's native sign in)
        foreach (var nonce in new[] { "xyz", Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("xyz"))) })
        {
            (await api.Post("/v1/auth/social", new
            {
                provider = "google", idToken = idp.Token("google", "g-1", owner.Email, ("nonce", nonce)), nonce = "xyz",
            })).Expect(200);
        }
        (await api.Post("/v1/auth/social", new { provider = "facebook", idToken = "x" })).Invalid("provider");
        (await api.Post("/v1/auth/social", new { provider = "google" })).Invalid("idToken");
        // With the second factor, the provider answers the challenge, as the password does
        var secret = (await api.Post("/v1/auth/mfa/setup", null, session)).Expect(200).S("secret");
        await api.Exec("update custom_user set totp_last_step = 0 where email = $1", owner.Email);
        (await api.Post("/v1/auth/mfa/enable", new
        {
            code = Platform.Code(secret, Platform.Step(DateTime.UtcNow)),
        }, session)).Expect(200);
        var challenge = (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "g-1", owner.Email)))).Expect(200);
        Assert.Equal("true", challenge.S("mfaRequired"));
        Assert.Null(challenge["accessToken"]);
    }

    /// <summary>A provider without client ids is off</summary>
    [Fact]
    public async Task SocialSignInNeedsTheProviderConfigured()
    {
        var api = fixture.Api;
        (await api.Post("/v1/auth/social", Social("google", "x"))).Problem(503, "social_login_unavailable");
        var owner = await api.SignUp("Loja Sem Social");
        Assert.Equal("[]", (await api.Get("/v1/auth/social", owner)).Expect(200)["providers"]!.ToJsonString());
    }

    /// <summary>
    /// An Apple account with the e-mail hidden is linked in Minha conta, then signs in; it is no one
    /// else's, and unlinked it signs in no more
    /// </summary>
    [Fact]
    public async Task LinkAnAppleAccount()
    {
        await using var idp = await FakeIdp.Start();
        await using var api = await idp.Api(fixture);
        var owner = await api.SignUp("Loja Apple");
        const string relay = "abc123@privaterelay.appleid.com";
        var token = idp.Token("apple", "a-1", relay);
        (await api.Post("/v1/auth/social", Social("apple", token))).Problem(401, "social_account_not_found");
        (await api.Post("/v1/auth/social/link", Social("apple", token))).Expect(401);
        var status = (await api.Post("/v1/auth/social/link", Social("apple", token), owner)).Expect(200);
        Assert.Equal("apple", status.S("identities.0.provider"));
        Assert.Equal(relay, status.S("identities.0.email"));
        Assert.Equal(1, await Mails(owner.Email, "social_login_linked"));
        // Linking it again is fine; another Apple account is not, until this one is unlinked
        (await api.Post("/v1/auth/social/link", Social("apple", token), owner)).Expect(200);
        (await api.Post("/v1/auth/social/link", Social("apple", idp.Token("apple", "a-2", relay)), owner))
            .Problem(409, "social_identity_exists");
        Assert.Equal(owner.Email, (await api.Post("/v1/auth/social", Social("apple", token))).Expect(200).S("user.email"));
        // Not for another user
        var other = await api.SignUp("Loja Outra");
        (await api.Post("/v1/auth/social/link", Social("apple", token), other)).Problem(409, "social_identity_taken");
        // Unlinked
        (await api.Delete("/v1/auth/social/google", owner)).Expect(404);
        status = (await api.Delete("/v1/auth/social/apple", owner)).Expect(200);
        Assert.Equal("[]", status["identities"]!.ToJsonString());
        (await api.Post("/v1/auth/social", Social("apple", token))).Problem(401, "social_account_not_found");
        (await api.Post("/v1/auth/social/link", Social("apple", idp.Token("apple", "a-2", relay)), owner)).Expect(200);
    }

    /// <summary>
    /// An owner turns the sign in with Google and Apple of a member off (the accounts unlinked, the
    /// sessions ended, an e-mail, the history of the membership) and on again; the password still works
    /// </summary>
    [Fact]
    public async Task AnOwnerTurnsOffTheSocialLoginOfAMember()
    {
        await using var idp = await FakeIdp.Start();
        await using var api = await idp.Api(fixture);
        var owner = await api.SignUp("Loja Social");
        var seller = await api.Member(owner, "seller");
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "s-1", seller.Email)))).Expect(200);
        var member = await api.MemberId(owner, seller.Email);
        var view = (await api.Get("/v1/users/" + member, owner)).Expect(200);
        Assert.Equal("true", view.S("user.socialLoginEnabled"));
        Assert.Equal("""["google"]""", view["user"]!["socialProviders"]!.ToJsonString());
        // Not by a seller nor by an admin
        (await api.Post($"/v1/users/{member}/disable-social-login", null, seller)).Expect(403);
        var admin = await api.Member(owner, "admin");
        (await api.Post($"/v1/users/{member}/disable-social-login", null, admin)).Expect(403);

        view = (await api.Post($"/v1/users/{member}/disable-social-login", null, owner)).Expect(200);
        Assert.Equal("false", view.S("user.socialLoginEnabled"));
        Assert.Equal("[]", view["user"]!["socialProviders"]!.ToJsonString());
        Assert.Equal(1, await Mails(seller.Email, "social_login_disabled"));
        (await api.Post("/v1/auth/refresh", new { refreshToken = seller.RefreshToken })).Problem(401, "token_invalid");
        var history = await api.Get($"/v1/users/{member}/revisions", owner);
        Assert.Equal(200, history.Status);
        Assert.Contains("socialLoginDisabledAt", history.Text);
        (await api.Post($"/v1/users/{member}/disable-social-login", null, owner)).Problem(409, "social_login_disabled");
        var token = idp.Token("google", "s-1", seller.Email);
        (await api.Post("/v1/auth/social", Social("google", token))).Problem(403, "social_login_disabled");
        var again = await api.SignIn(seller.Email);
        (await api.Post("/v1/auth/social/link", Social("google", token), again)).Problem(403, "social_login_disabled");
        Assert.Equal("owner", (await api.Get("/v1/auth/social", again)).Expect(200).S("disabledBy"));

        view = (await api.Post($"/v1/users/{member}/enable-social-login", null, owner)).Expect(200);
        Assert.Equal("true", view.S("user.socialLoginEnabled"));
        Assert.Equal(1, await Mails(seller.Email, "social_login_enabled"));
        (await api.Post($"/v1/users/{member}/enable-social-login", null, owner)).Problem(409, "social_login_enabled");
        (await api.Post("/v1/auth/social", Social("google", token))).Expect(200);

        // On oneself, the owner's own session is kept
        var self = await api.MemberId(owner, owner.Email);
        (await api.Post($"/v1/users/{self}/disable-social-login", null, owner)).Expect(200);
        (await api.Get("/v1/auth/me", owner)).Expect(200);
        (await api.Post("/v1/auth/refresh", new { refreshToken = owner.RefreshToken })).Expect(200);
    }

    /// <summary>
    /// The support turns it off at the user's request, with the reason, in the platform's audit; an
    /// owner cannot turn on what the support turned off, nor for a user of other companies
    /// </summary>
    [Fact]
    public async Task AnOperatorTurnsOffTheSocialLoginOfAUser()
    {
        await using var idp = await FakeIdp.Start();
        await using var api = await idp.Api(fixture);
        var (op, _, _, _) = await api.Operator();
        var owner = await api.SignUp("Loja Suporte Social");
        var seller = await api.Member(owner, "seller");
        var userId = seller.Auth.S("user.id");
        var path = "/v1/platform/users/" + userId;
        (await api.Post("/v1/auth/social", Social("apple", idp.Token("apple", "p-1", seller.Email)))).Expect(200);
        (await api.Post("/v1/auth/social", Social("google", idp.Token("google", "p-2", seller.Email)))).Expect(200);
        var listPath = "/v1/platform/users?q=" + Uri.EscapeDataString(seller.Email);
        var listed = Assert.Single((await api.Get(listPath, op)).Expect(200).AsArray())!;
        Assert.Equal(userId, listed.S("id"));
        Assert.Equal("""["google","apple"]""", listed["socialProviders"]!.ToJsonString());
        var detail = (await api.Get(path, op)).Expect(200);
        Assert.Equal("true", detail.S("socialLoginEnabled"));
        Assert.Equal(listed["socialProviders"]!.ToJsonString(), detail["socialProviders"]!.ToJsonString());
        (await api.Post(path + "/disable-social-login", new { }, op)).Invalid("reason");
        detail = (await api.Post(path + "/disable-social-login", new { reason = "Pedido do usuário por e-mail; identidade conferida" }, op))
            .Expect(200);
        Assert.Equal("false", detail.S("socialLoginEnabled"));
        Assert.Equal("platform", detail.S("socialLoginDisabledBy"));
        Assert.Equal("[]", detail["socialProviders"]!.ToJsonString());
        var disabled = Assert.Single((await api.Get(listPath, op)).Expect(200).AsArray())!;
        Assert.Equal("[]", disabled["socialProviders"]!.ToJsonString());
        Assert.Equal("0", detail.S("sessions"));
        Assert.Equal(1, await Mails(seller.Email, "social_login_disabled"));
        Assert.Equal(1, await api.Scalar<long>(
            "select count(*) from platform_audit where action = 'user.social_login_disabled' and target_id = $1", userId));
        (await api.Post(path + "/disable-social-login", new { reason = "De novo" }, op)).Problem(409, "social_login_disabled");
        var member = await api.MemberId(owner, seller.Email);
        (await api.Post($"/v1/users/{member}/enable-social-login", null, owner)).Problem(403, "social_login_disabled_by_platform");
        (await api.Post(path + "/enable-social-login", new { reason = "Pedido do usuário" }, op)).Expect(200);
        Assert.Equal(1, await Mails(seller.Email, "social_login_enabled"));
        (await api.Post("/v1/auth/social", Social("apple", idp.Token("apple", "p-1", seller.Email)))).Expect(200);

        // A user of two companies: either owner turns it off, only the support on
        var second = await api.SignUp("Loja Dois Social");
        var token = await api.Invite(second, seller.Email, "seller");
        var joined = (await api.Post($"/v1/auth/invitations/{token}/accept", new { password = TestApi.Password })).Expect(200);
        (await api.Post($"/v1/users/{member}/disable-social-login", null, owner)).Expect(200);
        (await api.Get("/v1/auth/me", seller with { AccessToken = joined.S("accessToken") })).Expect(200);
        (await api.Post($"/v1/users/{member}/enable-social-login", null, owner)).Problem(403, "multi_company_user");
    }
}
