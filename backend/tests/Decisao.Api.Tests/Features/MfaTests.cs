using Decisao.Api.Common.Security;
using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

/// <summary>The optional second factor of a user (02 §5.6): TOTP and recovery codes</summary>
[Collection("api")]
public sealed class MfaTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private static string UserId(Session session) => session.Auth.S("user.id");

    private Task<long> Mails(string address, string template) => Api.Scalar<long>(
        "select count(*) from email_outbox where to_email = $1 and template = $2", address.ToLowerInvariant(), template);

    /// <summary>
    /// A code of the app now, for the user: the step last taken is cleared first, so a test that
    /// runs within one 30 s step can take a code more than once
    /// </summary>
    private async Task<string> AppCode(Session session, string secret)
    {
        await Api.Exec("update custom_user set totp_last_step = 0 where id = $1", Guid.Parse(UserId(session)));
        return Totp.Code(secret, Totp.Step(DateTime.UtcNow));
    }

    /// <summary>Turns the second factor of the session's user on; its secret and recovery codes</summary>
    private async Task<(string Secret, List<string> Codes)> WithMfa(Session session)
    {
        var secret = (await Api.Post("/v1/auth/mfa/setup", null, session)).Expect(200).S("secret");
        var enabled = (await Api.Post("/v1/auth/mfa/enable", new { code = await AppCode(session, secret) }, session)).Expect(200);
        return (secret, enabled["recoveryCodes"]!.AsArray().Select(c => (string)c!).ToList());
    }

    private Task<Reply> Verify(string challenge, string code) => Api.Post("/v1/auth/mfa/verify", new { challenge, code });

    private Task<Reply> Password(Session session) =>
        Api.Post("/v1/auth/signin", new { email = session.Email, password = TestApi.Password });

    /// <summary>
    /// The user turns the second factor on with a code of the app; the password then asks for a
    /// code, of the app or a recovery code (each taken once); off with a code
    /// </summary>
    [Fact]
    public async Task AUserTurnsOnTheSecondFactor()
    {
        var owner = await Api.SignUp("Loja MFA");
        var other = await Api.SignIn(owner.Email);
        Assert.Equal("false", (await Api.Get("/v1/auth/mfa", owner)).Expect(200).S("enabled"));
        // Enable needs the setup first, and a right code
        (await Api.Post("/v1/auth/mfa/enable", new { code = "123456" }, owner)).Problem(409, "mfa_setup_required");
        var setup = (await Api.Post("/v1/auth/mfa/setup", null, owner)).Expect(200);
        var secret = setup.S("secret");
        Assert.StartsWith("otpauth://totp/", setup.S("otpauthUrl"));
        (await Api.Post("/v1/auth/mfa/enable", new { code = "000000" }, owner)).Invalid("code");
        var enabled = (await Api.Post("/v1/auth/mfa/enable", new { code = await AppCode(owner, secret) }, owner)).Expect(200);
        var codes = enabled["recoveryCodes"]!.AsArray().Select(c => (string)c!).ToList();
        Assert.Equal(10, codes.Count);
        Assert.Equal(1, await Mails(owner.Email, "mfa_enabled"));
        Assert.Equal("true", (await Api.Get("/v1/auth/me", owner)).Expect(200).S("user.mfaEnabled"));
        // The other sessions end
        (await Api.Post("/v1/auth/refresh", new { refreshToken = other.RefreshToken })).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/mfa/setup", null, owner)).Problem(409, "mfa_enabled");

        // The password answers a challenge, which opens nothing but verify
        var challenge = (await Password(owner)).Expect(200);
        Assert.Equal("true", challenge.S("mfaRequired"));
        Assert.Null(challenge["accessToken"]);
        var ch = challenge.S("challenge");
        (await Api.Get("/v1/auth/me", owner with { AccessToken = ch })).Problem(401, "token_invalid");
        (await Verify(ch, "000000")).Problem(401, "invalid_code");
        Assert.Equal(owner.CompanyId, (await Verify(ch, await AppCode(owner, secret))).Expect(200).S("company.id"));
        // The same step is not taken twice
        var code = await AppCode(owner, secret);
        (await Verify(ch, code)).Expect(200);
        (await Verify(ch, code)).Problem(401, "invalid_code");

        // A recovery code, in upper case and without the dash too, once
        var recovery = codes[0].Replace("-", "").ToUpperInvariant();
        (await Verify(ch, recovery)).Expect(200);
        (await Verify(ch, recovery)).Problem(401, "invalid_code");
        Assert.Equal(1, await Mails(owner.Email, "mfa_recovery_used"));
        Assert.Equal("9", (await Api.Get("/v1/auth/mfa", owner)).Expect(200).S("recoveryCodesLeft"));

        // New recovery codes: the old ones stop working
        var fresh = (await Api.Post("/v1/auth/mfa/recovery-codes", new { code = await AppCode(owner, secret) }, owner)).Expect(200);
        (await Verify(ch, codes[1])).Problem(401, "invalid_code");
        // A recovery code does not make new ones
        (await Api.Post("/v1/auth/mfa/recovery-codes", new { code = fresh.S("recoveryCodes.0") }, owner)).Invalid("code");

        // Off with a recovery code; the password alone signs in again, and the challenge is void
        (await Api.Post("/v1/auth/mfa/disable", new { code = fresh.S("recoveryCodes.1") }, owner)).Expect(204);
        Assert.Equal(1, await Mails(owner.Email, "mfa_disabled"));
        (await Verify(ch, await AppCode(owner, secret))).Problem(401, "token_invalid");
        (await Api.Post("/v1/auth/mfa/disable", new { code = "123456" }, owner)).Problem(409, "mfa_disabled");
        await Api.SignIn(owner.Email);
    }

    /// <summary>Wrong codes count as wrong passwords: five in a row lock the account</summary>
    [Fact]
    public async Task WrongCodesLockTheAccount()
    {
        var owner = await Api.SignUp("Loja Trava");
        await WithMfa(owner);
        var ch = (await Password(owner)).Expect(200).S("challenge");
        for (var i = 0; i < 4; i++)
        {
            (await Verify(ch, "000000")).Problem(401, "invalid_code");
        }
        // The right password does not clear the count
        ch = (await Password(owner)).Expect(200).S("challenge");
        (await Verify(ch, "000000")).Problem(401, "invalid_code");
        (await Password(owner)).Problem(401, "account_locked");
        (await Verify(ch, "000000")).Problem(401, "account_locked");
    }

    /// <summary>
    /// An invited user who already has an account and the second factor accepts with the password
    /// and then the code
    /// </summary>
    [Fact]
    public async Task AnInvitationAcceptedWithThePasswordAsksForTheCode()
    {
        var first = await Api.SignUp("Loja Um");
        var (secret, _) = await WithMfa(first);
        var second = await Api.SignUp("Loja Dois");
        var token = await Api.Invite(second, first.Email, "seller");
        var reply = (await Api.Post($"/v1/auth/invitations/{token}/accept", new { password = TestApi.Password })).Expect(200);
        Assert.Equal("true", reply.S("mfaRequired"));
        var auth = (await Verify(reply.S("challenge"), await AppCode(first, secret))).Expect(200);
        Assert.Equal(second.CompanyId, auth.S("company.id"));
    }

    /// <summary>
    /// In an emergency (the phone and the codes lost) an owner of a company of the user turns the
    /// second factor off: the user's sessions end, they get an e-mail, the membership's history keeps it
    /// </summary>
    [Fact]
    public async Task AnOwnerTurnsOffTheSecondFactorOfAMember()
    {
        var owner = await Api.SignUp("Loja Emergência");
        var seller = await Api.Member(owner, "seller");
        await WithMfa(seller);
        var member = await Api.MemberId(owner, seller.Email);
        Assert.Equal("true", (await Api.Get("/v1/users/" + member, owner)).Expect(200).S("user.mfaEnabled"));
        // Not by a seller, not on oneself
        var self = await Api.MemberId(owner, owner.Email);
        Assert.Equal(403, (await Api.Post($"/v1/users/{self}/reset-mfa", null, seller)).Status);
        await WithMfa(owner);
        (await Api.Post($"/v1/users/{self}/reset-mfa", null, owner)).Problem(409, "self");
        // An admin who is not an owner cannot
        var admin = await Api.Member(owner, "admin");
        Assert.Equal(403, (await Api.Post($"/v1/users/{member}/reset-mfa", null, admin)).Status);

        var reset = (await Api.Post($"/v1/users/{member}/reset-mfa", null, owner)).Expect(200);
        Assert.Equal("false", reset.S("user.mfaEnabled"));
        Assert.Equal(1, await Mails(seller.Email, "mfa_disabled"));
        Assert.Contains("mfaResetAt", (await Api.Get($"/v1/users/{member}/revisions", owner)).Expect(200).ToJsonString());
        (await Api.Post($"/v1/users/{member}/reset-mfa", null, owner)).Problem(409, "mfa_disabled");
        // The sessions of the member ended; the password alone signs in now
        (await Api.Post("/v1/auth/refresh", new { refreshToken = seller.RefreshToken })).Problem(401, "token_invalid");
        await Api.SignIn(seller.Email);
    }

    /// <summary>The support turns it off too, with the reason, in the platform's audit</summary>
    [Fact]
    public async Task AnOperatorTurnsOffTheSecondFactorOfAUser()
    {
        var (op, _, _, _) = await Api.Operator();
        var owner = await Api.SignUp("Loja Suporte MFA");
        await WithMfa(owner);
        var path = "/v1/platform/users/" + UserId(owner);
        Assert.Equal("true", (await Api.Get(path, op)).Expect(200).S("mfaEnabled"));
        (await Api.Post(path + "/reset-mfa", new { }, op)).Invalid("reason");
        var detail = (await Api.Post(path + "/reset-mfa", new { reason = "Perdeu o celular; identidade conferida" }, op)).Expect(200);
        Assert.Equal("false", detail.S("mfaEnabled"));
        Assert.Equal("0", detail.S("sessions"));
        Assert.Equal(1, await Mails(owner.Email, "mfa_disabled"));
        Assert.Equal(1, await Api.Scalar<long>(
            "select count(*) from platform_audit where action = 'user.mfa_reset' and target_id = $1", UserId(owner)));
        (await Api.Post(path + "/reset-mfa", new { reason = "De novo" }, op)).Problem(409, "mfa_disabled");
        (await Api.Post(path + "/reset-mfa", new { reason = "x" }, owner)).Problem(401, "token_invalid");
    }
}
