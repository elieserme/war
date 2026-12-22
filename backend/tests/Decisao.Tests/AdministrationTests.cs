using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    [Fact]
    public async Task PasswordResetExpiresExactlyAtThirtyMinutes()
    {
        var clock = new DispatchClock { Time = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) };
        using var configured = app.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<TimeProvider>(clock)));
        using var c = configured.CreateClient();
        c.BaseAddress = new Uri("http://localhost/v1/auth/");
        var doc = Cnpj.WithDigits("880001230077");
        var email = Email(doc);
        await Call(c, "signup", Signup(doc), 201);
        await Call(c, "recover-password", new { email }, 202);
        var token = await Link(email, "reset");
        clock.Time = clock.Time.AddMinutes(30);
        await Call(c, "reset-password", new { token, newPassword = "Reset123456" }, 422);
        await Call(c, "signin", new { email, password = Password });
    }

    [Fact]
    public void BusinessConflictsDoNotInvalidateTheSession()
    {
        static int? Status(object entity) => ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)
            Decisao.Api.Auth.AuthFlow.ConcurrencyError([entity])).StatusCode;
        Assert.Equal(401, Status(new LoginSession { RefreshHash = "" }));
        Assert.Equal(409, Status(new Invitation { Document = "", TradeName = "", Email = "", TokenHash = "" }));
    }

    private static readonly IDataProtectionProvider TestKeys = new EphemeralDataProtectionProvider();

    /// <summary>Captures a simulated delivery instead of contacting an SMTP server.</summary>
    private async Task<List<MailMessageData>> Deliver()
    {
        var messages = new List<MailMessageData>();
        var protector = TestKeys.CreateProtector(MailMessageData.Purpose);
        var queue = new MailQueue(db.Source);
        while (await queue.Dispatch((payload, _) =>
        {
            var data = JsonSerializer.Deserialize<MailMessageData>(protector.Unprotect(payload))!;
            messages.Add(data);
            return Task.CompletedTask;
        }, default)) { }
        return messages;
    }

    /// <summary>Reads the queued link for the specified recipient and mail template.</summary>
    private async Task<string> Link(string email, string template) =>
        (await Deliver()).Single(x => x.Recipient == email && x.Template == template).Token!;

    /// <summary>Checks that replaying a password reset cannot restore any prior session.</summary>
    [Fact]
    public async Task PasswordResetIsSingleUseAndEndsEverySession()
    {
        var doc = Cnpj.WithDigits("880001230001");
        var email = Email(doc);
        using var c = Client();
        using var other = Client();
        Use(c, await Call(c, "signup", Signup(doc), 201));
        Use(other, await Call(other, "signin", new { email, password = Password }));
        await Call(c, "change-password", new { currentPassword = "wrong", newPassword = Password }, 422);
        await Call(c, "change-password", new { currentPassword = Password, newPassword = "Local123456" }, 204);
        await Call(c, "me");
        await Call(other, "me", status: 401);
        await Call(c, "recover-password", new { email = Email("unknown") }, 202);
        await Call(c, "recover-password", new { email }, 202);
        var token = await Link(email, "reset");
        await Call(c, "reset-password", new { token, newPassword = "short" }, 422);
        var reset = new { token, newPassword = "Reset123456" };
        await Call(c, "reset-password", reset, 204);
        await Call(c, "reset-password", reset, 422);
        await Call(c, "me", status: 401);
        await Call(c, "signin", new { email, password = "Local123456" }, 401);
        await Call(c, "signin", new { email, password = reset.newPassword });
    }

    /// <summary>Checks mobile session continuity and isolation between account holders.</summary>
    [Fact]
    public async Task MobileSessionsSurviveRotationAndArePrivate()
    {
        var doc = Cnpj.WithDigits("770001230001");
        using var c = Client();
        using var device = Client();
        using var stranger = Client();
        Use(c, await Call(c, "signup", Signup(doc), 201));
        Use(stranger, await Call(stranger, "signup", Signup(Cnpj.WithDigits("770001230002")), 201));
        var auth = await Call(device, "signin", new { email = Email(doc), password = Password });
        var list = await Call(c, "sessions");
        Assert.Equal(new[] { "companyId", "companyName", "current", "expiresAt", "familyId", "ip", "lastUsedAt", "startedAt", "userAgent" },
            list[0].EnumerateObject().Select(p => p.Name).Order());
        Assert.True(list[0].GetProperty("current").GetBoolean());
        var family = Value(list[1], "familyId");
        Use(device, await Call(device, "refresh", new { refreshToken = Value(auth, "refreshToken") }));
        Assert.Equal(family, Value((await Call(device, "sessions"))[0], "familyId"));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync("sessions/" + family)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync("sessions/" + family)).StatusCode);
        await Call(device, "me", status: 401);
    }

    /// <summary>Exercises role assignment through invitation, membership and subsequent changes.</summary>
    [Fact]
    public async Task CompanyRoleInvitationAndMembershipLifecycle()
    {
        using var owner = Client();
        using var guest = Client();
        using var outside = Client();
        Use(owner, await Call(owner, "signup", Signup(Cnpj.WithDigits("660001230001")), 201));
        Use(outside, await Call(outside, "signup", Signup(Cnpj.WithDigits("660001230002")), 201));
        var role = new { code = "auditor", name = "Auditoria", permissionCodes = new[] { "stores.read" } };
        var created = await Call(owner, "../roles", role, 201);
        var roleId = Value(created, "id");
        await Call(outside, "../roles/" + roleId, status: 404);
        var ownerRole = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "owner");
        var me = await Call(owner, "me");
        var ownerId = Value(me.GetProperty("user"), "id");
        var storeId = me.GetProperty("stores")[0].GetGuid();
        var suspendOwner = new { status = "suspended", roleIds = new[] { Value(ownerRole, "id") } };
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync("../users/" + ownerId, suspendOwner)).StatusCode);
        var email = Email("auditor");
        var invite = new { email, roleIds = new[] { roleId }, storeIds = new[] { storeId } };
        var invited = await Call(owner, "../users/invitations", invite, 201);
        await Call(owner, "../users/invitations", invite, 409);
        var old = await Link(email, "invite");
        await Call(owner, "../users/invitations/" + Value(invited, "id") + "/resend", new {});
        await Call(guest, "invitations/" + old, status: 404);
        var route = "invitations/" + await Link(email, "invite");
        Assert.False((await Call(guest, route)).GetProperty("hasAccount").GetBoolean());
        var acceptance = new { name = "Convidado", password = Password };
        var auth = await Call(guest, route + "/accept", acceptance);
        Assert.Equal(storeId, Assert.Single(auth.GetProperty("stores").EnumerateArray()).GetGuid());
        Use(guest, auth);
        await Call(guest, route + "/accept", acceptance, 404);
        await Call(guest, "../users", status: 403);
        await Call(guest, "../roles", role, 403);
        Assert.Equal(storeId, (await Call(guest, "stores"))[0].GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync("../roles/" + roleId)).StatusCode);
        var edit = new { role.code, role.name, permissionCodes = new[] { "products.read" } };
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("../roles/" + roleId, edit)).StatusCode);
        await Call(guest, "stores", status: 403);
        var id = Value(auth.GetProperty("user"), "id");
        await Call(outside, "../users/" + id, status: 404);
        foreach (var (path, total) in new[] { ("../users", "2"), ("../users/invitations", "1") })
        {
            using var response = await owner.GetAsync(path + "?page=2&size=1");
            response.EnsureSuccessStatusCode();
            Assert.Equal(total, Assert.Single(response.Headers.GetValues("X-Total-Count")));
            Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        }
        Assert.Equal(2, (await Call(owner, "../users")).GetArrayLength());
        foreach (var status in new[] { "suspended", "active" })
        {
            var result = await owner.PutAsJsonAsync("../users/" + id, new { status, invite.roleIds, invite.storeIds });
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            await Call(guest, "me", status: 401);
        }
        await Call(guest, "signin", new { email, password = Password });
    }

    /// <summary>Checks that failed mail remains retryable and successful mail loses its protected payload.</summary>
    [Fact]
    public async Task MailFailureDefersRetryAndSuccessClearsCiphertext()
    {
        await Deliver();
        using var c = Client();
        var doc = Cnpj.WithDigits("550001230001");
        await Call(c, "signup", Signup(doc), 201);
        var queue = new MailQueue(db.Source);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            queue.Dispatch((_, _) => throw new IOException(), default));
        await using var cmd = db.Source.CreateCommand("""
            UPDATE identity.mail_outbox SET next_attempt = now()
            WHERE attempts = 1 AND next_attempt > now() RETURNING payload
            """);
        Assert.DoesNotContain(Email(doc), Assert.IsType<string>(await cmd.ExecuteScalarAsync()));
        Assert.Equal(Email(doc), Assert.Single(await Deliver()).Recipient);
        await using var check = db.Source.CreateCommand("SELECT count(*) FROM identity.mail_outbox WHERE sent_at IS NOT NULL AND payload <> ''");
        Assert.Equal(0L, await check.ExecuteScalarAsync());
    }

    [Fact]
    public async Task MailClaimReleasesLockAndRejectsStaleCompletion()
    {
        await Deliver();
        using var c = Client();
        await Call(c, "signup", Signup(Cnpj.WithDigits("550001230009")), 201);
        var queue = new MailQueue(db.Source);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.Dispatch(async (payload, ct) =>
        {
            Assert.False(await queue.Dispatch((_, _) => Task.CompletedTask, ct));
            // Simulate lease expiry while the original delivery is in flight.
            await using var expire = db.Source.CreateCommand("""
                UPDATE identity.mail_outbox SET next_attempt = now()
                WHERE sent_at IS NULL AND payload = @payload AND next_attempt > now()
                """);
            expire.CommandTimeout = 3;
            expire.Parameters.AddWithValue("payload", payload);
            Assert.Equal(1, await expire.ExecuteNonQueryAsync(ct));
            Assert.True(await queue.Dispatch((_, _) => Task.CompletedTask, ct));
        }, default));
        Assert.Equal("Mail lease lost.", error.Message);
        Assert.Empty(await Deliver());
    }

    /// <summary>Requires both MFA completion and the latest invitation before activating access.</summary>
    [Fact]
    public async Task MembershipWaitsForMfaAndRequiresTheCurrentInvitation()
    {
        using var owner = Client();
        using var guest = Client();
        using var anonymous = Client();
        var first = Cnpj.WithDigits("470012340091");
        var second = Cnpj.WithDigits("470012340092");
        Use(owner, await Call(owner, "signup", Signup(first), 201));
        Use(guest, await Call(guest, "signup", Signup(second), 201));
        var secret = Value(await Call(guest, "mfa/setup", new {}), "secret");
        var enabled = await Call(guest, "mfa/enable", new { code = Totp.Code(secret, Totp.Step(DateTime.UtcNow) - 1) });
        var code = enabled.GetProperty("recoveryCodes")[0].GetString();
        var seller = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        var email = Email(second);
        var input = new { email, roleIds = new[] { Value(seller, "id") } };
        const string route = "../users/invitations";
        var invite = await Call(owner, route, input, 201);
        Assert.Equal(new[] { "acceptedAt", "createdAt", "email", "expiresAt", "id", "name", "roleIds", "status", "storeIds" },
            invite.EnumerateObject().Select(x => x.Name).Order());
        var manage = route + "/" + Value(invite, "id");
        var path = "invitations/" + await Link(email, "invite");
        var preview = await Call(anonymous, path);
        Assert.Equal(new[] { "companyName", "email", "expiresAt", "hasAccount" },
            preview.EnumerateObject().Select(p => p.Name).Order());
        var challenge = Value(await Call(anonymous, path + "/accept", new { password = Password }), "challenge");
        await Call(anonymous, "mfa/verify", new { challenge, code = "incorrect" }, 401);
        Assert.Single((await Call(guest, "me")).GetProperty("companies").EnumerateArray());
        await Call(anonymous, path);
        Assert.Equal("pending", Value(Assert.Single((await Call(owner, route)).EnumerateArray()), "status"));
        await Call(owner, manage + "/resend", new {});
        await Call(anonymous, "mfa/verify", new { challenge, code }, 401);
        path = "invitations/" + await Link(email, "invite");
        challenge = Value(await Call(guest, path + "/accept", new {}), "challenge");
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(manage)).StatusCode);
        await Call(anonymous, "mfa/verify", new { challenge, code }, 401);
        Assert.Single((await Call(guest, "me")).GetProperty("companies").EnumerateArray());
        await Call(owner, route, input, 201);
        path = "invitations/" + await Link(email, "invite");
        challenge = Value(await Call(guest, path + "/accept", new {}), "challenge");
        var accepted = await Call(anonymous, "mfa/verify", new { challenge, code });
        Assert.Equal(first, Value(accepted.GetProperty("company"), "id"));
        Assert.Equal("accepted", Value(Assert.Single((await Call(owner, route)).EnumerateArray()), "status"));
        Assert.Equal(2, accepted.GetProperty("companies").GetArrayLength());
        await Call(anonymous, "mfa/verify", new { challenge, code }, 401);
        await Call(anonymous, path, status: 404);
        Assert.Equal(9, (await Call(guest, "mfa")).GetProperty("recoveryCodesLeft").GetInt32());
    }

    /// <summary>Exercises revoked links and acceptance by an already authenticated recipient.</summary>
    [Fact]
    public async Task CancelledInvitationAndExistingSignedInAccount()
    {
        using var owner = Client();
        using var guest = Client();
        var first = Cnpj.WithDigits("470012340001");
        var second = Cnpj.WithDigits("470012340002");
        Use(owner, await Call(owner, "signup", Signup(first), 201));
        var signedIn = await Call(guest, "signup", Signup(second), 201);
        Use(guest, signedIn);
        var seller = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        var email = Email(second).ToLowerInvariant();
        var input = new { email, roleIds = new[] { Value(seller, "id") } };
        var invite = await Call(owner, "../users/invitations", input, 201);
        var previous = await Link(email, "invite");
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.DeleteAsync("../users/invitations/" + Value(invite, "id"))).StatusCode);
        await Call(guest, "invitations/" + previous + "/accept", new {}, 404);
        await Call(owner, "../users/invitations", input, 201);
        var route = "invitations/" + await Link(email, "invite");
        Assert.True((await Call(guest, route)).GetProperty("hasAccount").GetBoolean());
        var joined = await Call(guest, route + "/accept", new {});
        Assert.Equal(Value(signedIn.GetProperty("user"), "id"), Value(joined.GetProperty("user"), "id"));
        Assert.Equal(2, joined.GetProperty("companies").GetArrayLength());
        Assert.Equal("seller", joined.GetProperty("roles")[0].GetString());
        Use(guest, joined);
        await Call(guest, "../users", status: 403);
        var result = await guest.PutAsJsonAsync("me", new { name = "Perfil", locale = "pt-BR" });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("Perfil", Value((await Call(guest, "me")).GetProperty("user"), "name"));
    }

    /// <summary>Races changes to ownership to ensure the company retains an active owner.</summary>
    [Fact]
    public async Task ConcurrentOwnerSuspensionsLeaveOneOwner()
    {
        using var first = Client();
        using var second = Client();
        var auth = await Call(first, "signup", Signup(Cnpj.WithDigits("310012340001")), 201);
        Use(first, auth);
        var email = Email("coowner");
        var owner = (await Call(first, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "owner");
        var roleIds = new[] { Value(owner, "id") };
        await Call(first, "../users/invitations", new { email, roleIds }, 201);
        var route = "invitations/" + await Link(email, "invite") + "/accept";
        var joined = await Call(second, route, new { name = "Outro", password = Password });
        Use(second, joined);
        var input = new { status = "suspended", roleIds };
        var results = await Task.WhenAll(
            first.PutAsJsonAsync("../users/" + Value(auth.GetProperty("user"), "id"), input),
            second.PutAsJsonAsync("../users/" + Value(joined.GetProperty("user"), "id"), input));
        Assert.Equal(new[] { 200, 409 }, results.Select(x => (int)x.StatusCode).Order());
        await Call(results[0].IsSuccessStatusCode ? second : first, "me");
    }
}
