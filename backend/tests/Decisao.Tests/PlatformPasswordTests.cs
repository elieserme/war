using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Api.Auth;
using Decisao.Api.Common.Security;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks that a password change retains only the current session and requires fresh MFA.</summary>
    [Fact]
    public async Task PlatformPasswordChangeKeepsOnlyCurrentSessionAndRequiresFreshChallenge()
    {
        const string root = "/v1/platform/auth/";
        using var active = app.CreateClient();
        using var previous = app.CreateClient();
        var email = Email(Ids.New().ToString("N"));
        var currentPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var newPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await PlatformAuth.Create(db.Source, email, "Operator", currentPassword);
        var body = new { currentPassword, newPassword };
        Assert.Equal(HttpStatusCode.Unauthorized, (await active.PutAsJsonAsync(root + "password", body)).StatusCode);
        // Obtains a platform challenge using the specified password.
        async Task<JsonElement> Challenge(string password)
        {
            var response = await active.PostAsJsonAsync(root + "signin", new { email, password });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var initial = await Challenge(currentPassword);
        var secret = Value(initial, "secret");
        // Completes the platform challenge at the selected authenticator time step.
        async Task<JsonElement> Enter(HttpClient client, JsonElement input, long step)
        {
            var result = await client.PostAsJsonAsync(root + "verify", new {
                challenge = Value(input, "challenge"), code = Totp.Code(secret, step) });
            result.EnsureSuccessStatusCode();
            var login = await result.Content.ReadFromJsonAsync<JsonElement>();
            client.DefaultRequestHeaders.Authorization = new("Bearer", Value(login, "accessToken"));
            return login;
        }
        var old = await Enter(previous, initial, Totp.Step(DateTime.UtcNow));
        var keep = await Enter(active, await Challenge(currentPassword), Totp.Step(DateTime.UtcNow) + 1);
        var pending = await Challenge(currentPassword);
        foreach (var invalid in new[] { body with { newPassword = "short" }, body with { newPassword = currentPassword },
                     body with { currentPassword = "wrong" } })
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await active.PutAsJsonAsync(root + "password", invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await previous.GetAsync(root + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await active.PutAsJsonAsync(root + "password", body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await active.GetAsync(root + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previous.GetAsync(root + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previous.PostAsJsonAsync(root + "refresh",
            new { refreshToken = Value(old, "refreshToken") })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previous.PostAsJsonAsync(root + "recover",
            new { challenge = Value(pending, "challenge"), code = old.GetProperty("recoveryCodes")[0].GetString() })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await previous.PostAsJsonAsync(root + "signin",
            new { email, password = currentPassword })).StatusCode);
        var next = await Challenge(newPassword);
        Assert.Equal("totp", Value(next, "step"));
        var audit = await active.GetFromJsonAsync<JsonElement>("/v1/platform/audit?action=password_changed&accountEmail=" + email);
        var row = Assert.Single(audit.GetProperty("items").EnumerateArray());
        Assert.Equal(email, Value(row, "actorEmail"));
        Assert.DoesNotContain(newPassword, row.GetRawText());
        Assert.Equal(HttpStatusCode.OK, (await active.PostAsJsonAsync(root + "refresh",
            new { refreshToken = Value(keep, "refreshToken") })).StatusCode);
    }
}
