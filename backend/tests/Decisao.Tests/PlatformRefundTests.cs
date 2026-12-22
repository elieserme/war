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
    /// <summary>Signs in a platform reviewer with separate administrative credentials.</summary>
    private async Task<JsonElement> LoginOperator(HttpClient client)
    {
        const string auth = "/v1/platform/auth/";
        var email = Email(Ids.New().ToString("N"));
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        await PlatformAuth.Create(db.Source, email, "Operator", password);
        // Submits a platform review command with the expected HTTP status.
        async Task<JsonElement> Post(string action, object body)
        {
            var response = await client.PostAsJsonAsync(auth + action, body);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync(auth + "signin", new { email, password = "invalid" })).StatusCode);
        var challenge = await Post("signin", new { email, password });
        Assert.Equal("setup", Value(challenge, "step"));
        var secret = Value(challenge, "secret");
        var code = Totp.Code(secret, Totp.Step(DateTime.UtcNow));
        var input = new { challenge = Value(challenge, "challenge"), code };
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync(auth + "verify", input with { code = "bad" })).StatusCode);
        var login = await Post("verify", input);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(auth + "verify", input)).StatusCode);
        var next = await Post("signin", new { email, password });
        Assert.Equal("totp", Value(next, "step"));
        Assert.False(next.TryGetProperty("secret", out var value) && value.ValueKind == JsonValueKind.String);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync(auth + "verify", new { challenge = Value(next, "challenge"), code })).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Value(login, "accessToken"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(auth + "me")).StatusCode);
        return login;
    }

    /// <summary>Checks platform credential rotation and revocation.</summary>
    [Fact]
    public async Task PlatformSessionsRotateAndRevoke()
    {
        const string auth = "/v1/platform/auth/";
        using var client = app.CreateClient();
        var login = await LoginOperator(client);
        var input = new { refreshToken = Value(login, "refreshToken") };
        var rotated = await client.PostAsJsonAsync(auth + "refresh", input);
        rotated.EnsureSuccessStatusCode();
        var next = await rotated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(auth + "me")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", Value(next, "accessToken"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(auth + "me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(auth + "refresh", input)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(auth + "me")).StatusCode);
        var another = await LoginOperator(client);
        var signout = new { refreshToken = Value(another, "refreshToken") };
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync(auth + "signout", signout)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(auth + "me")).StatusCode);
        await db.Session.RunAsync(db.Scope(db.TenantId), async (ctx, ct) => {
            Assert.Empty(await ctx.Set<PlatformAccount>().ToListAsync(ct));
            Assert.Empty(await ctx.Set<PlatformSession>().ToListAsync(ct));
            Assert.Empty(await ctx.Set<PlatformAudit>().ToListAsync(ct));
            return true;
        });
    }

    /// <summary>Exercises the operator decision for a pending refund notice.</summary>
    private async Task VerifyPlatformReview(HttpClient owner, CompanyScope scope, Guid invoice, decimal amount)
    {
        using var client = app.CreateClient();
        var path = $"/v1/platform/tenants/{scope.TenantId}/companies/{scope.CompanyId}/invoices/{invoice}/refund-reviews";
        var post = path + "/dismiss";
        var input = new { paymentId = "other-review", cumulativeAmount = amount, reason = "Different settlement verified" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await owner.GetAsync("/v1/platform/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(post, input)).StatusCode);
        var login = await LoginOperator(client);
        var actor = login.GetProperty("account").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/billing/refund-reviews")).StatusCode);
        Assert.Contains("other-review", await client.GetStringAsync(path));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path.Replace(scope.CompanyId.ToString(), Ids.New().ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(post, input with { reason = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(post, input with { paymentId = "review-pay" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(post, input with { cumulativeAmount = amount - 1 })).StatusCode);
        var calls = await Task.WhenAll(client.PostAsJsonAsync(post, input), client.PostAsJsonAsync(post, input));
        Assert.All(calls, x => Assert.Equal(HttpStatusCode.NoContent, x.StatusCode));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(post, input with { reason = "Changed" })).StatusCode);
        Assert.Contains(input.reason, await client.GetStringAsync(path));
        await db.Session.RunAsync(scope, async (ctx, ct) => {
            var result = await ctx.Set<RefundDismissal>().SingleAsync(ct);
            Assert.Equal(actor, result.AdministratorId);
            Assert.Equal(input.reason, result.Reason);
            var audit = await ctx.Set<Revision>().SingleAsync(x => x.ActorId == actor, ct);
            Assert.Contains("RefundDismissal", audit.Changes);
            Assert.DoesNotContain(input.reason, audit.Changes);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Sao_Paulo"));
            Assert.Equal(9L, await ctx.Database.SqlQuery<long>(
                $"SELECT saas.additional_seats({today}) AS \"Value\"").SingleAsync(ct));
            var payment = await ctx.Set<ApprovedPayment>().SingleAsync(x => x.InvoiceId == invoice, ct);
            Assert.Equal("review-pay", payment.PaymentId);
            Assert.Equal(amount, await ctx.Set<RefundCredit>().Where(x => x.ApprovedPaymentId == payment.Id).SumAsync(x => x.Amount, ct));
            return true;
        });
    }
}
