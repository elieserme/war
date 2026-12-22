using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Api.Auth;
using Decisao.Api.Common.Security;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Requires another operator for reset and rejects recovery replay.</summary>
    [Fact]
    public async Task PlatformRecoveryIsSingleUseAndRequiresAnotherOperatorForReset()
    {
        const string path = "/v1/platform/auth/";
        using var client = app.CreateClient();
        using var other = app.CreateClient();
        var email = Email(Ids.New().ToString("N"));
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        await PlatformAuth.Create(db.Source, email, "Target", password);
        // Starts a platform session for recovery testing.
        async Task<JsonElement> Login()
        {
            var response = await client.PostAsJsonAsync(path + "signin", new { email, password });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        // Completes authenticator setup for the test operator.
        async Task<JsonElement> Enroll(JsonElement setup)
        {
            Assert.Equal("setup", Value(setup, "step"));
            var code = Totp.Code(Value(setup, "secret"), Totp.Step(DateTime.UtcNow));
            var response = await client.PostAsJsonAsync(path + "verify", new { challenge = Value(setup, "challenge"), code });
            response.EnsureSuccessStatusCode();
            var session = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(10, session.GetProperty("recoveryCodes").GetArrayLength());
            client.DefaultRequestHeaders.Authorization = new("Bearer", Value(session, "accessToken"));
            return session;
        }
        var first = await Enroll(await Login());
        var target = first.GetProperty("account").GetProperty("id").GetGuid();
        var codes = first.GetProperty("recoveryCodes");
        var input = new { challenge = Value(await Login(), "challenge"), code = codes[0].GetString() };
        var replies = await Task.WhenAll(client.PostAsJsonAsync(path + "recover", input),
            client.PostAsJsonAsync(path + "recover", input));
        Assert.Single(replies, x => x.StatusCode == HttpStatusCode.Unauthorized);
        var setup = await replies.Single(x => x.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(setup.TryGetProperty("accessToken", out _));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "refresh",
            new { refreshToken = Value(first, "refreshToken") })).StatusCode);
        var interrupted = await Login();
        Assert.Equal("recovery", Value(interrupted, "step"));
        var retry = input with { challenge = Value(interrupted, "challenge") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "recover", retry)).StatusCode);
        var resume = await client.PostAsJsonAsync(path + "recover", retry with { code = codes[1].GetString() });
        var second = await Enroll(await resume.Content.ReadFromJsonAsync<JsonElement>());
        var reset = new { email, reason = "Identity checked by second operator" };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path + "reset-factor", reset)).StatusCode);
        var administrator = await LoginOperator(other);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await other.PostAsJsonAsync(path + "reset-factor", reset with { reason = " " })).StatusCode);
        var outstanding = Value(await Login(), "challenge");
        Assert.Equal(HttpStatusCode.NoContent, (await other.PostAsJsonAsync(path + "reset-factor", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsJsonAsync(path + "reset-factor", reset)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "refresh",
            new { refreshToken = Value(second, "refreshToken") })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path + "recover",
            new { challenge = outstanding, code = second.GetProperty("recoveryCodes")[0].GetString() })).StatusCode);
        await PlatformIdentity.Run(db.Source, async ctx => {
            var audit = await ctx.Set<PlatformAudit>().SingleAsync(x => x.AccountId == target && x.Action == "factor_reset");
            Assert.Equal(administrator.GetProperty("account").GetProperty("id").GetGuid(), audit.AdministratorId);
            Assert.Equal(reset.reason, audit.Reason);
            Assert.Equal(2, await ctx.Set<PlatformAudit>().CountAsync(x => x.AccountId == target && x.Action == "recovery_code_used"));
            Assert.Empty((await ctx.Set<PlatformAccount>().SingleAsync(x => x.Id == target)).Recovery);
            return true;
        }, default);
        await Enroll(await Login());
        const string auditPath = "/v1/platform/audit";
        var actorEmail = Value(administrator.GetProperty("account"), "email");
        var filter = auditPath + "?accountEmail=" + Uri.EscapeDataString(email.ToUpperInvariant());
        var response = await other.GetAsync(filter + "&actorEmail=" + Uri.EscapeDataString(actorEmail) + "&action=factor_reset");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var resetAudit = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
        Assert.Equal(actorEmail, Value(resetAudit, "actorEmail"));
        Assert.Equal(email, Value(resetAudit, "accountEmail"));
        Assert.Equal(reset.reason, Value(resetAudit, "reason"));
        Assert.False(resetAudit.TryGetProperty("passwordHash", out _));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await other.GetAsync(filter + "&action=created&after=" + Value(resetAudit, "id"))).StatusCode);
        for (var i = 0; i < 21; i++)
            await PlatformIdentity.Run(db.Source, async ctx => {
                var account = await ctx.Set<PlatformAccount>().SingleAsync(x => x.Id == target);
                PlatformIdentity.Audit(ctx, account, "authentication_failed");
                return true;
            }, default);
        var failures = filter + "&action=authentication_failed";
        var firstPage = await other.GetFromJsonAsync<JsonElement>(failures);
        var secondPage = await other.GetFromJsonAsync<JsonElement>(failures + "&after=" + Value(firstPage, "next"));
        var entries = firstPage.GetProperty("items").EnumerateArray().Concat(secondPage.GetProperty("items").EnumerateArray()).ToArray();
        Assert.Equal(22, entries.Length);
        Assert.Equal(22, entries.Select(x => Value(x, "id")).Distinct().Count());
        Assert.All(entries, entry => Assert.False(entry.TryGetProperty("actorEmail", out var who) && who.ValueKind == JsonValueKind.String));
        using var anonymous = app.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(auditPath)).StatusCode);
    }
}
