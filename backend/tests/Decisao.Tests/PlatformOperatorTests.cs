using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Api.Common.Security;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks self-lockout prevention and persistent session revocation.</summary>
    [Fact]
    public async Task PlatformOperatorsCannotBlockThemselvesOrReopenRevokedSessions()
    {
        const string path = "/v1/platform/accounts";
        const string auth = "/v1/platform/auth/";
        using var first = app.CreateClient();
        using var second = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync(path)).StatusCode);
        var initial = await LoginOperator(first);
        var firstId = initial.GetProperty("account").GetProperty("id").GetGuid();
        var email = Email(Ids.New().ToString("N"));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var input = new { email, name = "Other administrator", password };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await first.PostAsJsonAsync(path, input with { password = "short" })).StatusCode);
        var created = await first.PostAsJsonAsync(path, input);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var profile = await created.Content.ReadFromJsonAsync<JsonElement>();
        var secondId = profile.GetProperty("id").GetGuid();
        Assert.False(profile.GetProperty("mfaEnabled").GetBoolean());
        Assert.False(profile.TryGetProperty("passwordHash", out _));
        Assert.Equal(HttpStatusCode.Conflict, (await first.PostAsJsonAsync(path, input with { email = email.ToUpperInvariant() })).StatusCode);
        var setup = await second.PostAsJsonAsync(auth + "signin", new { email, password });
        setup.EnsureSuccessStatusCode();
        var challenge = await setup.Content.ReadFromJsonAsync<JsonElement>();
        var login = await second.PostAsJsonAsync(auth + "verify", new {
            challenge = Value(challenge, "challenge"), code = Totp.Code(Value(challenge, "secret"), Totp.Step(DateTime.UtcNow)) });
        login.EnsureSuccessStatusCode();
        var other = await login.Content.ReadFromJsonAsync<JsonElement>();
        second.DefaultRequestHeaders.Authorization = new("Bearer", Value(other, "accessToken"));
        // Changes an operator's active state for the access test.
        async Task<HttpStatusCode> Set(HttpClient actor, Guid id, string action) =>
            (await actor.PostAsJsonAsync($"{path}/{id}/{action}", new {})).StatusCode;
        Assert.Equal(HttpStatusCode.Forbidden, await Set(first, firstId, "block"));
        var race = await Task.WhenAll(Set(first, secondId, "block"), Set(second, firstId, "block"));
        Assert.Single(race, status => status == HttpStatusCode.NoContent);
        Assert.Single(race, status => status == HttpStatusCode.Unauthorized);
        var won = race[0] == HttpStatusCode.NoContent;
        var winner = won ? first : second;
        var loser = won ? second : first;
        var blocked = won ? secondId : firstId;
        var list = await winner.GetFromJsonAsync<JsonElement>(path);
        var row = list.EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == blocked);
        Assert.Equal("blocked", Value(row, "status"));
        Assert.False(row.TryGetProperty("protectedSecret", out _));
        Assert.Equal(HttpStatusCode.NoContent, await Set(winner, blocked, "block"));
        Assert.Equal(HttpStatusCode.NoContent, await Set(winner, blocked, "unblock"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await loser.GetAsync(auth + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await loser.PostAsJsonAsync(auth + "refresh",
            new { refreshToken = Value(won ? other : initial, "refreshToken") })).StatusCode);
        var audit = await winner.GetFromJsonAsync<JsonElement>("/v1/platform/audit?accountEmail=" + Value(row, "email"));
        var actions = audit.GetProperty("items").EnumerateArray().ToArray();
        foreach (var action in new[] { "operator_blocked", "operator_unblocked" })
        {
            var item = Assert.Single(actions, x => Value(x, "action") == action);
            Assert.Equal(Value((won ? initial : other).GetProperty("account"), "email"), Value(item, "actorEmail"));
        }
    }
}
