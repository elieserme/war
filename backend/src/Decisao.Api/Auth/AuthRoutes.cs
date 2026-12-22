using Decisao.Api.Fiscal;
using Decisao.Api.Commercial;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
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
    /// <summary>Registers identity dependencies required by the HTTP handlers.</summary>
    internal static void Register(WebApplicationBuilder builder)
    {
        var key = Convert.FromBase64String(builder.Configuration["Auth:SigningKey"]
            ?? throw new InvalidOperationException("Set Auth__SigningKey to a base64 signing key."));
        if (key.Length < 32) throw new InvalidOperationException("Use at least 32 random bytes.");
        var signing = new SymmetricSecurityKey(key);
        var services = builder.Services;
        services.AddSingleton(signing);
        var protection = services.AddDataProtection();
        if (builder.Configuration["Auth:KeyDirectory"] is { Length: > 0 } authPath)
            protection.PersistKeysToFileSystem(new DirectoryInfo(authPath)).SetApplicationName("Decisao.Api");
        if (builder.Configuration["Fiscal:KeyDirectory"] is { Length: > 0 } fiscalPath &&
            Path.IsPathFullyQualified(fiscalPath) && Directory.Exists(fiscalPath))
            services.AddKeyedSingleton<IDataProtectionProvider>("fiscal", (_,_) =>
                DataProtectionProvider.Create(new DirectoryInfo(fiscalPath), b => b.SetApplicationName("Decisao.Fiscal")));
        services.AddSingleton(sp =>
        {
            var provider = builder.Configuration["Mail:KeyDirectory"] is { Length: > 0 } path
                ? DataProtectionProvider.Create(new DirectoryInfo(path))
                : sp.GetRequiredService<IDataProtectionProvider>();
            return new MailProtection(provider.CreateProtector(MailMessageData.Purpose));
        });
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

    /// <summary>Maps account and company-session endpoints to the identity flow.</summary>
    internal static void MapIdentityRoutes(this WebApplication app)
    {
        var api = app.MapGroup("/v1").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            return await http.RequestServices.GetRequiredService<AuthFlow>()
                .Run(http, () => next(context));
        });
        var group = api.MapGroup("/auth");
        var login = group.MapGroup("").AllowAnonymous().RequireRateLimiting("login");
        login.MapPost("/signup", (SignUpRequest input, AuthFlow flow) => flow.Register(input));
        login.MapPost("/signin", (SignIn input, AuthFlow flow) => flow.Login(input));
        login.MapPost("/refresh", (Refresh input, AuthFlow flow) => flow.Renew(input));
        login.MapPost("/mfa/verify", (Factor input, AuthFlow flow) => flow.Verify(input));
        login.MapPost("/recover-password", (RecoveryRequest request, AuthFlow flow) => flow.Recover(request));
        login.MapPost("/reset-password", (PasswordRequest request, AuthFlow flow) => flow.Reset(request));
        login.MapGet("/invitations/{token}", (string token, AuthFlow flow) => flow.Preview(token));
        login.MapPost("/invitations/{token}/accept", (string token, Acceptance? request, AuthFlow flow) => flow.Accept(token, request));
        // Account recovery and session management remain accessible while commercial writes are on billing hold.
        var secure = group.MapGroup("").RequireAuthorization().WithMetadata(new AllowedDuringBillingHold());
        secure.MapPost("/change-password", (PasswordRequest request, AuthFlow flow) => flow.ChangePassword(request))
            .RequireRateLimiting("login");
        secure.MapGet("/sessions", (AuthFlow flow) => flow.ListSessions());
        secure.MapDelete("/sessions/{id:guid}", (Guid id, AuthFlow flow) => flow.EndSession(id));
        var admin = api.MapGroup("").RequireAuthorization();
        admin.MapCommercial();
        admin.MapFiscal();
        admin.MapGet("/billing/annual-seats/quote", (int quantity, AuthFlow flow) => flow.AnnualSeats(quantity));
        admin.MapPost("/billing/plan/monthly/restore", (AuthFlow flow, CancelMonthlyOrder order) => flow.RestoreMonthly(order));
        admin.MapPost("/billing/plan/monthly/cancel", (AuthFlow flow, CancelMonthlyOrder order) => flow.CancelMonthly(order)).WithMetadata(new AllowedDuringBillingHold());
        admin.MapPost("/billing/plan/monthly", (AuthFlow flow, MonthlyOrder order) => flow.ConfirmMonthly(order));
        admin.MapGet("/billing/access", (AuthFlow flow) => flow.AccessStatus());
        admin.MapGet("/billing/plan", (AuthFlow flow) => flow.SubscriptionPlan(false));
        admin.MapPost("/billing/plan/trial", (AuthFlow flow) => flow.SubscriptionPlan(true));
        admin.MapGet("/billing/refund-reviews", (AuthFlow flow) => flow.RefundReviews());
        admin.MapGet("/billing/annual-seats/history", (Guid? after, AuthFlow flow) => flow.AnnualSeatHistory(after));
        admin.MapPost("/billing/annual-seats", (AnnualSeatOrder order, AuthFlow flow) => flow.AnnualSeats(order.Quantity, order));
        admin.MapGet("/stores", (AuthFlow flow) => flow.Stores());
        secure.MapPut("/me", (EditAccount input, AuthFlow flow) => flow.Edit(input));
        admin.MapDelete("/users/invitations/{id:guid}", (Guid id, AuthFlow flow) => flow.CancelInvitation(id));
        admin.MapGet("/permissions", (AuthFlow flow) => flow.ListPermissions());
        admin.MapGet("/roles", (AuthFlow flow) => flow.ListRoles());
        admin.MapGet("/roles/{id:guid}", (Guid id, AuthFlow flow) => flow.GetRole(id));
        admin.MapPost("/roles", (RoleInput input, AuthFlow flow) => flow.SaveRole(null, input));
        admin.MapPut("/roles/{id:guid}", (Guid id, RoleInput input, AuthFlow flow) => flow.SaveRole(id, input));
        admin.MapDelete("/roles/{id:guid}", (Guid id, AuthFlow flow) => flow.DeleteRole(id));
        admin.MapGet("/users", (AuthFlow flow) => flow.Members());
        admin.MapGet("/users/{id:guid}", (Guid id, AuthFlow flow) => flow.Members(id));
        admin.MapPut("/users/{id:guid}", (Guid id, MemberInput input, AuthFlow flow) => flow.UpdateMember(id, input));
        admin.MapGet("/users/invitations", (AuthFlow flow) => flow.Invitations());
        admin.MapPost("/users/invitations", (InviteInput input, AuthFlow flow) => flow.Invite(input));
        admin.MapPost("/users/invitations/{id:guid}/resend", (Guid id, AuthFlow flow) => flow.Resend(id));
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
