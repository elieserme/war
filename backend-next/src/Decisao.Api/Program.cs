using Decisao.Nfce;
using Decisao.Api.Auth;
using Decisao.Api.Billing;
using Decisao.Infrastructure;
using FastEndpoints;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
// Invitation paths contain one-time codes. Omit request URLs from the default host logs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Services.AddFastEndpoints();
builder.Services.AddSingleton<INfeWriter,NfeWriter>();
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("App"));
AuthRoutes.Register(builder);
PlatformAuth.Register(builder);
PaymentNotification.Register(builder);
var app = builder.Build();
if (args is ["billing-monthly"])
{
    var actor = builder.Configuration.GetValue<Guid>("Billing:Monthly:ActorId");
    if (actor == Guid.Empty) throw new InvalidOperationException("Missing monthly billing actor.");
    await MonthlyBilling.Run(app.Services.GetRequiredService<NpgsqlDataSource>(), actor);
    return;
}
if (args is ["platform-admin-create"])
{
    await PlatformAuth.Provision(app.Services.GetRequiredService<NpgsqlDataSource>());
    return;
}
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapIdentityRoutes();
PaymentNotification.Map(app);
PlatformRefunds.Map(app);
PlatformAuth.Map(app);
app.UseFastEndpoints();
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
    public override void Configure()
    {
        Get("/health/live");
        AllowAnonymous();
    }

    public override Task HandleAsync(CancellationToken ct) => Send.OkAsync(ct);
}
public partial class Program { }
