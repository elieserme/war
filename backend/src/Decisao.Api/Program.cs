using System.Net;
using Decisao.Api.Deployment;
using Microsoft.AspNetCore.HttpOverrides;
using Decisao.Nfce;
using Decisao.Api.Auth;
using Decisao.Api.Billing;
using Decisao.Infrastructure;
using FastEndpoints;
using Npgsql;

// Maintenance commands exit before the web host starts. Keep database setup out of normal API startup.
if (args is ["migrate"])
{
    await DatabaseSetup.Run();
    return;
}
if (args is ["healthcheck"])
{
    using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
    Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
    return;
}
// The scheduler and the one-shot command share billing logic but have different host lifetimes.
if (args is ["billing-monthly-worker"] or ["billing-monthly"])
{
    var billing = Host.CreateApplicationBuilder();
    var actor = billing.Configuration.GetValue<Guid>("Billing:Monthly:ActorId");
    if (actor == Guid.Empty) throw new InvalidOperationException("Missing monthly billing actor.");
    billing.Services.AddPersistence(billing.Configuration.GetConnectionString("App"));
    billing.Services.AddHostedService(sp => new MonthlyWorker(
        ct => MonthlyBilling.Run(sp.GetRequiredService<NpgsqlDataSource>(), actor, ct),
        sp.GetRequiredService<ILogger<MonthlyWorker>>()));
    using var host = billing.Build();
    if (args[0] == "billing-monthly-worker") await host.RunAsync();
    else await MonthlyBilling.Run(host.Services.GetRequiredService<NpgsqlDataSource>(), actor);
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Invitation paths contain one-time codes. Omit request URLs from the default host logs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>()?
    .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray() ?? [];
foreach (var origin in origins)
    if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || origin != uri.GetLeftPart(UriPartial.Authority) ||
        uri.UserInfo.Length != 0 || (uri.Scheme != "https" && !(uri.IsLoopback && uri.Scheme == "http")))
        throw new InvalidOperationException("Invalid browser origin. Use HTTPS without a trailing slash.");
if (origins.Length > 0)
    builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy.WithOrigins(origins)
        .AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("X-Total-Count", "Content-Disposition", "X-Request-Id")));
builder.Services.AddFastEndpoints();
builder.Services.AddSingleton<INfeWriter,NfeWriter>();
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("App"));
AuthRoutes.Register(builder);
PlatformAuth.Register(builder);
PaymentNotification.Register(builder);
var app = builder.Build();
if (args is ["platform-admin-create"])
{
    await PlatformAuth.Provision(app.Services.GetRequiredService<NpgsqlDataSource>());
    return;
}
if (builder.Configuration["Proxy:Address"] is { Length: > 0 } address)
{
    var proxy = IPAddress.Parse(address);
    var options = new ForwardedHeadersOptions {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1
    };
    options.KnownProxies.Add(proxy);
    app.UseForwardedHeaders(options);
}
if (origins.Length > 0) app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapIdentityRoutes();
PaymentNotification.Map(app);
PlatformRefunds.Map(app);
PlatformAuth.Map(app);
app.UseFastEndpoints();
// A successful process probe alone cannot detect missing schema access. This query requires no business rows.
app.MapGet("/health/ready", async (NpgsqlDataSource source, CancellationToken ct) =>
{
    try
    {
        await using var cmd = source.CreateCommand("SELECT 1 FROM organization.store LIMIT 0");
        await cmd.ExecuteNonQueryAsync(ct);
        return Results.Ok();
    }
    catch (NpgsqlException)
    {
        return Results.StatusCode(503);
    }
});
app.Run();

public sealed class Live : EndpointWithoutRequest
{
    /// <summary>Maps anonymous process liveness separately from database readiness.</summary>
    public override void Configure()
    {
        Get("/health/live");
        AllowAnonymous();
    }

    /// <summary>Confirms the HTTP process is serving requests without probing dependencies.</summary>
    public override Task HandleAsync(CancellationToken ct) => Send.OkAsync(ct);
}
public partial class Program { }
