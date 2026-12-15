using Decisao.Api.Common.Http;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Demo;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Persistence.Interceptors;
using Decisao.Api.Features.Auth.Shared;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using FastEndpoints.Swagger;
using Scalar.AspNetCore;
using Microsoft.EntityFrameworkCore;

// seed-demo [options]: the demonstration company, made through this API on the loopback
var seedDemo = args.Length > 0 && args[0] == DemoCommand.Name;
// platform-operator --email --name: an operator of the platform (the first one above all)
var platformOperator = args.Length > 0 && args[0] == Decisao.Api.Features.Platform.PlatformOperatorCommand.Name;
DemoOptions? demoOptions = null;
if (seedDemo)
{
    try
    {
        demoOptions = DemoOptions.Parse(args[1..]);
    }
    catch (ArgumentException e)
    {
        Console.Error.WriteLine($"{DemoCommand.Name}: {e.Message}");
        Environment.ExitCode = 1;
        return;
    }
    DemoCommand.PrepareEnvironment();
}
var settings = AppSettings.FromEnvironment();
var builder = WebApplication.CreateBuilder(seedDemo || platformOperator ? [] : args);

builder.Logging.SetMinimumLevel(settings.LogLevel switch
{
    "debug" => LogLevel.Debug,
    "warn" => LogLevel.Warning,
    "error" => LogLevel.Error,
    _ => LogLevel.Information,
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.AddServerHeader = false;
    kestrel.Limits.MaxRequestBodySize = settings.MaxBodyBytes;
    if (seedDemo)
    {
        kestrel.Listen(System.Net.IPAddress.Loopback, 0);
        return;
    }
    kestrel.ListenAnyIP(settings.Port, listen =>
    {
        if (settings.TlsCertFile.Length > 0)
        {
            // HTTP/2 and HTTP/1.1 by ALPN; the certificate renewed without a restart, and the
            // client certificates of TLS_CLIENT_CA_FILE (TlsListener)
            listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
            listen.UseHttps(new TlsListener(settings).Options());
        }
    });
});

builder.Services.AddSingleton(settings);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<JwtTokens>();
builder.Services.AddSingleton<Passwords>();
builder.Services.AddSingleton<AccessCache>();
builder.Services.AddSingleton<WriteSlots>();
builder.Services.AddSingleton<Decisao.Api.Features.Reports.ReportSlots>();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<AuditTrail>();
builder.Services.AddScoped<Authenticator>();
builder.Services.AddScoped<Writes>();
builder.Services.AddScoped<Decisao.Api.Infrastructure.Jobs.Retention>();
builder.Services.AddSingleton<ImageUrls>();
builder.Services.AddSingleton<Images>();
builder.Services.AddSingleton<Decisao.Api.Features.Utils.Lookups>();
if (settings.MailMock)
{
    builder.Services.AddSingleton<Decisao.Api.Common.Mail.IMailer, Decisao.Api.Common.Mail.MockMailer>();
}
else
{
    builder.Services.AddSingleton<Decisao.Api.Common.Mail.IMailer, Decisao.Api.Common.Mail.SmtpMailer>();
}
if (settings.JobsEnabled)
{
    builder.Services.AddHostedService<Decisao.Api.Infrastructure.Jobs.JobRunner>();
}
builder.Services.AddSingleton<TokenIssuer>();
builder.Services.AddScoped<Decisao.Api.Features.Auth.Me.Profiles>();
builder.Services.AddScoped<Decisao.Api.Features.Billing.Payments>();
builder.Services.AddSingleton<Sealer>();
builder.Services.AddSingleton<SocialVerifier>();
builder.Services.AddSingleton<Decisao.Api.Features.Health.StorageHealth>();
builder.Services.AddScoped<Decisao.Api.Features.Platform.PlatformAuthenticator>();
builder.Services.AddScoped<Decisao.Api.Features.Finance.Ledger>();
builder.Services.AddScoped<Decisao.Api.Features.Stock.StockService>();
builder.Services.AddScoped<Decisao.Api.Features.Support.Tickets>();
builder.Services.AddScoped<Decisao.Api.Features.ServiceOrders.OrderAttachments>();
builder.Services.AddSingleton<Decisao.Api.Features.Fiscal.Acbr>();
builder.Services.AddScoped<Decisao.Api.Features.Fiscal.FiscalService>();
builder.Services.AddScoped<Decisao.Api.Features.Purchases.PurchaseFlows>();
builder.Services.AddScoped<Decisao.Api.Features.Sales.Charges>();
builder.Services.AddScoped<Decisao.Api.Features.SalesOrders.SaleFlows>();
builder.Services.AddScoped<Decisao.Api.Features.ServiceOrders.ServiceOrderFlows>();
if (settings.StorageBackend == "memory")
{
    builder.Services.AddSingleton<IObjectStorage, MemoryStorage>();
}
else
{
    builder.Services.AddSingleton<IObjectStorage, S3Storage>();
}
builder.Services.AddSingleton<TenantStampInterceptor>();
builder.Services.AddSingleton<AuditInterceptor>();
builder.Services.AddSingleton<TenantSqlGuard>();
builder.Services.AddSingleton<Decisao.Api.Infrastructure.Sync.ChangeNotes>();
builder.Services.AddSingleton<Decisao.Api.Infrastructure.Sync.Changes>();
builder.Services.AddHostedService<Decisao.Api.Infrastructure.Sync.ChangeListener>();
builder.Services.AddHostedService<Decisao.Api.Infrastructure.Sync.PushService>();
// A pool of contexts with options built once (singleton interceptors): building the options
// and a new context per request was over a tenth of the CPU of a simple GET
var connectionString = settings.ConnectionString();
builder.Services.AddPooledDbContextFactory<AppDbContext>((services, options) =>
{
    DesignTimeDbContextFactory.Configure(options, connectionString);
    options.AddInterceptors(services.GetRequiredService<TenantStampInterceptor>(), services.GetRequiredService<AuditInterceptor>(),
        services.GetRequiredService<Decisao.Api.Infrastructure.Sync.ChangeNotes>());
    if (settings.TenantSqlCheck)
    {
        options.AddInterceptors(services.GetRequiredService<TenantSqlGuard>());
    }
});
builder.Services.AddScoped(AppDbContext.Rent);
if (settings.CorsEnabled)
{
    builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
        .WithOrigins(settings.AdminUrl, settings.WebUrl)
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
        .AllowAnyHeader()
        .AllowCredentials()
        .WithExposedHeaders("Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After")));
}
builder.Services.AddCompression();
builder.Services.AddFastEndpoints();
// The OpenAPI document is generated from the endpoints: /openapi/v1.json, read by Scalar at /docs
builder.Services.SwaggerDocument(openApi =>
{
    openApi.ShortSchemaNames = true;
    openApi.EnableJWTBearerAuth = false;
    openApi.AutoTagPathSegmentIndex = 2;
    openApi.SerializerSettings = options => JsonConventions.Configure(options);
    openApi.DocumentSettings = document =>
    {
        document.DocumentName = "v1";
        document.Title = "decisao.net API";
        document.Version = "v1";
        OpenApiConventions.MapJsonNodes(document.SchemaSettings);
        document.DocumentProcessors.Add(new OpenApiConventions());
    };
});

var app = builder.Build();
SecurityLog.Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Api.Security");
ImageUrls.Current = app.Services.GetRequiredService<ImageUrls>();
// A bad MAIL_FROM stops the start, not the first e-mail
app.Services.GetRequiredService<Decisao.Api.Common.Mail.IMailer>();

if (settings.MigrateAtStart)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
}
await using (var scope = app.Services.CreateAsyncScope())
{
    await PermissionSync.Run(scope.ServiceProvider.GetRequiredService<AppDbContext>());
}
if (platformOperator)
{
    Environment.ExitCode = await Decisao.Api.Features.Platform.PlatformOperatorCommand.Run(app.Services, args[1..]);
    return;
}

Metrics.Use(app);
app.UseRequestIds();
// The hardening headers of every answer; what signs in is never kept by a cache
app.Use((context, next) =>
{
    // As the answer starts: an error answer clears what was set before it
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        var path = context.Request.Path.Value ?? "";
        if (path.StartsWith("/v1/auth/", StringComparison.Ordinal) || path.StartsWith("/v1/platform/auth/", StringComparison.Ordinal))
        {
            headers.CacheControl = "no-store";
        }
        return Task.CompletedTask;
    });
    return next();
});
// Outermost but the request id: the problems of ErrorHandling are compressed too
app.UseResponseCompression();
app.UseMiddleware<ErrorHandling>();
if (settings.TlsCertFile.Length > 0)
{
    app.Use((context, next) =>
    {
        context.Response.Headers.StrictTransportSecurity = "max-age=31536000";
        return next(context);
    });
}
app.UseStatusAnswers();
if (settings.CorsEnabled)
{
    app.UseCors();
}
app.UseMiddleware<BodyLimit>();
app.UseRouting();
app.UseMiddleware<JsonBodies>();
app.UseFastEndpoints(config =>
{
    JsonConventions.Configure(config.Serializer.Options);
    config.Errors.StatusCode = 422;
    config.Errors.ContentType = "application/problem+json";
    config.Errors.ResponseBuilder = ValidationProblems.Build;
    config.Binding.JsonExceptionTransformer = ValidationProblems.JsonFailure;
    config.Endpoints.RoutePrefix = null;
    // No endpoint goes through ASP.NET Core's authorization: each one asks for its caller
    // (Authenticator, PlatformAuthenticator) and answers 401 or 403 itself
    config.Endpoints.Configurator = endpoint => endpoint.AllowAnonymous();
});
app.MapGet("/openapi/v1.json", OpenApiConventions.Serve).ExcludeFromDescription();
app.MapScalarApiReference("/docs", scalar => scalar
    .WithTitle("decisao.net API")
    .WithOpenApiRoutePattern("/openapi/{documentName}.json"));

if (seedDemo)
{
    Environment.ExitCode = await DemoCommand.Run(app, demoOptions!, settings);
    return;
}
// /metrics on the internal listener, when METRICS_ADDR is set (02 §13)
await Metrics.Serve(settings.MetricsAddr, app.Lifetime, app.Logger);
app.Run();

public partial class Program;
