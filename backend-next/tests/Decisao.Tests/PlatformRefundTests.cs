using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    private async Task VerifyPlatformReview(HttpClient owner, CompanyScope scope, Guid invoice, decimal amount)
    {
        const string issuer = "https://platform.example.invalid";
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "test" };
        var config = new OpenIdConnectConfiguration { Issuer = issuer };
        config.SigningKeys.Add(key);
        using var host = app.WithWebHostBuilder(b => b.UseSetting("Platform:Authority", issuer)
            .ConfigureServices(s => s.Configure<JwtBearerOptions>("platform-refunds", o => o.Configuration = config)));
        using var client = host.CreateClient();
        var path = $"/v1/platform/tenants/{scope.TenantId}/companies/{scope.CompanyId}/invoices/{invoice}/refund-reviews";
        var post = path + "/dismiss";
        var input = new { paymentId = "other-review", cumulativeAmount = amount, reason = "Different settlement verified" };
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path)).StatusCode);
        client.DefaultRequestHeaders.Authorization = owner.DefaultRequestHeaders.Authorization;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(post, input)).StatusCode);
        var actor = Ids.New();
        void Sign(string role, string amr)
        {
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
                Issuer = issuer, Audience = "decisao-platform", Expires = DateTime.UtcNow.AddMinutes(5),
                Claims = new Dictionary<string, object> { ["sub"] = actor.ToString(), ["role"] = role, ["amr"] = amr },
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256)
            });
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }
        Sign("owner", "mfa");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
        Sign("platform_admin", "pwd");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(post, input)).StatusCode);
        Sign("platform_admin", "mfa");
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
