using Decisao.Api;
using Decisao.Api.Auth;
using Decisao.Api.Billing;
using Decisao.Api.Deployment;
using Decisao.Infrastructure;
using Decisao.Nfce;
using Npgsql;

if (await MaintenanceCommands.TryRun(args)) return;

var builder = WebApplication.CreateBuilder(args);
// Invitation paths contain one-time codes. Omit request URLs from the default host logs.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
var corsEnabled = builder.AddBrowserCors();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<INfeWriter, NfeWriter>();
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

app.UseConfiguredProxy();
app.Use(RequestMetrics.Measure);
if (corsEnabled) app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.MapIdentityRoutes();
PaymentNotification.Map(app);
PlatformRefunds.Map(app);
PlatformAuth.Map(app);
app.MapHealthRoutes();
app.Run();

public partial class Program { }
