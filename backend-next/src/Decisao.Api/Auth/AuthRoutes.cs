using System.Threading.RateLimiting;
using Decisao.Api.Features.Auth.SignUp;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;

namespace Decisao.Api.Auth;

internal sealed record SignIn(string? Email, string? Password, string? TenantId);
internal sealed record Refresh(string? RefreshToken);
internal sealed record Selection(string? TenantId);
internal sealed record SignOut(bool AllDevices = false, string? RefreshToken = null);
internal sealed record Factor(string? Code, string? Challenge = null);

internal static class AuthRoutes
{
    internal static void Register(WebApplicationBuilder builder)
    {
        var key = Convert.FromBase64String(builder.Configuration["Auth:SigningKey"]
            ?? throw new InvalidOperationException("Set Auth__SigningKey to a base64 signing key."));
        if (key.Length < 32) throw new InvalidOperationException("Use at least 32 random bytes.");
        var signing = new SymmetricSecurityKey(key);
        var services = builder.Services;
        services.AddSingleton(signing);
        services.AddDataProtection();
        services.AddSingleton<PasswordHasher<Account>>();
        services.AddScoped<AuthFlow>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = new()
            {
                IssuerSigningKey = signing, ValidIssuer = "decisao", ValidAudience = "decisao-api",
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256], ClockSkew = TimeSpan.Zero,
                ValidateIssuerSigningKey = true, ValidateLifetime = true
            };
        });
        services.AddAuthorization();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.AddPolicy("login", c => RateLimitPartition.GetFixedWindowLimiter(
                c.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
                { PermitLimit = 40, Window = TimeSpan.FromMinutes(1) }));
        });
    }

    internal static void MapIdentityRoutes(this WebApplication app)
    {
        var group = app.MapGroup("/v1/auth").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            return await http.RequestServices.GetRequiredService<AuthFlow>()
                .Run(http, () => next(context));
        });
        var login = group.MapGroup("").AllowAnonymous().RequireRateLimiting("login");
        login.MapPost("/signup", (SignUpRequest input, AuthFlow flow) => flow.Register(input));
        login.MapPost("/signin", (SignIn input, AuthFlow flow) => flow.Login(input));
        login.MapPost("/refresh", (Refresh input, AuthFlow flow) => flow.Renew(input));
        login.MapPost("/mfa/verify", (Factor input, AuthFlow flow) => flow.Verify(input));
        var secure = group.MapGroup("").RequireAuthorization();
        secure.MapGet("/me", (AuthFlow flow) => flow.Me());
        secure.MapPost("/switch-tenant", (Selection input, AuthFlow flow) => flow.Switch(input));
        secure.MapPost("/signout", (SignOut? input, AuthFlow flow) => flow.Logout(input));
        secure.MapGet("/mfa", (AuthFlow flow) => flow.Status());
        secure.MapPost("/mfa/setup", (AuthFlow flow) => flow.Setup());
        foreach (var action in new[] { "enable", "disable", "recovery-codes" })
            secure.MapPost("/mfa/" + action, (Factor input, AuthFlow flow) => flow.ChangeFactor(action, input))
                .RequireRateLimiting("login");
        secure.MapGet("/stores", (AuthFlow flow) => flow.Stores());
    }
}
