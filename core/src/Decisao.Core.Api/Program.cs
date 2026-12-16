using System.Net;
using Decisao.Core.Api.Cli;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Features.Contracts;
using Decisao.Core.Api.Features.Dashboard;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Health;
using Decisao.Core.Api.Features.Platform;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Features.ServiceOrders;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Features.Support;
using Decisao.Core.Api.Features.Sync;
using Decisao.Core.Api.Features.Users;
using Decisao.Core.Api.Features.Util;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Jobs;
using Decisao.Core.Api.Infrastructure.Logging;
using Decisao.Core.Api.Infrastructure.Mail;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using Scalar.AspNetCore;

var isSeedDemo = args.Length > 0 && args[0] == CliCommands.SeedDemoName;
var isPlatformOperator = args.Length > 0 && args[0] == CliCommands.PlatformOperatorName;
CliCommands.DemoOptions? demoOptions = null;
if (isSeedDemo)
{
    try
    {
        demoOptions = CliCommands.DemoOptions.Parse(args[1..]);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine($"{CliCommands.SeedDemoName}: {ex.Message}");
        Environment.ExitCode = 1;
        return;
    }
    Environment.SetEnvironmentVariable("JOBS_ENABLED", "false");
}

var settings = AppSettings.FromEnvironment();

var builder = WebApplication.CreateSlimBuilder(isSeedDemo || isPlatformOperator ? [] : args);

builder.Logging.SetMinimumLevel(settings.LogLevel switch
{
    "debug" => LogLevel.Debug,
    "warn" or "warning" => LogLevel.Warning,
    "error" => LogLevel.Error,
    _ => LogLevel.Information,
});
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

// Kestrel lean config with request limits matching Go API
builder.WebHost.UseKestrelHttpsConfiguration();
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = settings.MaxBodyBytes;
    options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
    options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(1);
    if (isSeedDemo)
        options.Listen(IPAddress.Loopback, 0);
    else
        options.Listen(IPAddress.Any, settings.Port);
});

// Zero-reflection JSON serializer context
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
    // Money and quantities as decimal strings (D06): the converters of the context's attribute only
    // apply to its own options, so the responses get them here too
    options.SerializerOptions.Converters.Add(new DecimalStringJsonConverter());
    options.SerializerOptions.Converters.Add(new DecimalAwareJsonObjectConverter());
    options.SerializerOptions.Converters.Add(new DecimalAwareJsonArrayConverter());
});

// Native .NET 10 DataAnnotations validation via Source Generator
builder.Services.AddValidation();

// Built-in OpenAPI + Scalar docs (no Swashbuckle)
builder.Services.AddOpenApi("v1", options =>
{
    options.AddDocumentTransformer((doc, _, _) =>
    {
        doc.Info.Title = "decisao.net Core API (Native AOT)";
        doc.Info.Version = "v1";
        doc.Info.Description = "ASP.NET Core 10 Native AOT port of decisao.net API (Npgsql + Minimal APIs + Local OpenAC.Net/Unimake.DFe).";
        return Task.CompletedTask;
    });
});

// CORS (only when enabled + origins configured)
if (settings.CorsEnabled)
{
    var origins = settings.AllowedCorsOrigins();
    if (origins.Length > 0)
    {
        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                policy.WithOrigins(origins)
                    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
                    .AllowAnyHeader()
                    .AllowCredentials()
                    .WithExposedHeaders("Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After");
            });
        });
    }
}

// Core singletons (NpgsqlDataSource + Security + AccessCache + Local Fiscal)
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(_ =>
{
    var dsBuilder = new NpgsqlDataSourceBuilder(settings.BuildNpgsqlConnectionString());
    return dsBuilder.Build();
});
builder.Services.AddSingleton<DbSession>();
builder.Services.AddSingleton(_ => new PasswordHasher(settings.PasswordHashMaxConcurrent));
builder.Services.AddSingleton(_ =>
    File.Exists(settings.JwtPublicKeyLocation)
        ? JwtService.FromSettings(settings)
        : JwtService.CreateEphemeral(settings.JwtIssuer, settings.JwtAudience));
builder.Services.AddSingleton(_ => SecretSealer.FromSettings(settings));
builder.Services.AddSingleton<AccessCache>();
builder.Services.AddSingleton<LocalNfseService>();
builder.Services.AddSingleton<SyncEventHub>();
builder.Services.AddCoreCompression();

if (settings.MailMock)
    builder.Services.AddSingleton<IMailer, MockMailer>();
else
    builder.Services.AddSingleton<IMailer, SmtpMailer>();

if (settings.JobsEnabled)
    builder.Services.AddHostedService<ApiBackgroundJobs>();

// Zero-reflection Storage (Memory or S3 SigV4 HttpClient) + ImageService
builder.Services.AddHttpClient("S3Storage", client => client.Timeout = TimeSpan.FromSeconds(30))
    .AddStandardResilienceHandler();
builder.Services.AddSingleton<IFileStorage>(sp =>
{
    var s = sp.GetRequiredService<AppSettings>();
    if (string.Equals(s.StorageBackend, "s3", StringComparison.OrdinalIgnoreCase))
    {
        var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient("S3Storage");
        return new S3SigV4FileStorage(http, s);
    }
    return new MemoryFileStorage();
});
builder.Services.AddSingleton<ImageService>();

// Resilient HTTP client (Polly v8) for external lookups (ViaCEP, BrasilAPI, IBGE)
builder.Services.AddHttpClient("ExternalLookups", client => client.Timeout = TimeSpan.FromSeconds(10))
    .AddStandardResilienceHandler();

// Resilient HTTP client (Polly v8) for local isolated NF-e/NFC-e JIT worker
builder.Services.AddHttpClient<FiscalWorkerClient>(client =>
{
    client.BaseAddress = new Uri(settings.FiscalWorkerUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
}).AddStandardResilienceHandler();

// Fast no-retry HTTP client for /health probe of the fiscal worker
builder.Services.AddHttpClient(FiscalWorkerClient.HealthClientName, client =>
{
    if (!string.IsNullOrEmpty(settings.FiscalWorkerUrl))
        client.BaseAddress = new Uri(settings.FiscalWorkerUrl);
    client.Timeout = TimeSpan.FromMilliseconds(250);
});

var app = builder.Build();

// Optional startup migrations + permission catalog sync
if (settings.MigrateAtStart)
{
    var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Core.Startup");
    try
    {
        var dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();
        await MigrationRunner.MigrateAsync(dataSource, logger);
        var db = app.Services.GetRequiredService<DbSession>();
        await PermissionCatalog.SyncPermissionsAsync(db, logger);
    }
    catch (Exception ex) when (app.Environment.IsDevelopment())
    {
        logger.LogWarning(ex, "Skipping startup migration in Development (database unreachable)");
    }
}

if (isPlatformOperator)
{
    Environment.ExitCode = await CliCommands.RunPlatformOperatorAsync(app.Services, args[1..]);
    return;
}

if (!string.IsNullOrEmpty(settings.MetricsAddr))
    CoreMetrics.Use(app);

app.UseResponseCompression();
app.UseCoreApiMiddlewares(hasTls: !string.IsNullOrEmpty(settings.TlsCertFile));
if (settings.CorsEnabled && settings.AllowedCorsOrigins().Length > 0)
    app.UseCors();

// Cached OpenAPI JSON (generated once on first request) + Scalar interactive UI
byte[]? cachedOpenApiV1 = null;
var openApiGate = new SemaphoreSlim(1, 1);
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method) &&
        context.Request.Path.Equals("/openapi/v1.json", StringComparison.Ordinal))
    {
        var cached = Volatile.Read(ref cachedOpenApiV1);
        if (cached is not null)
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength = cached.Length;
            await context.Response.Body.WriteAsync(cached, context.RequestAborted);
            return;
        }

        await openApiGate.WaitAsync(context.RequestAborted);
        try
        {
            cached = Volatile.Read(ref cachedOpenApiV1);
            if (cached is null)
            {
                var originalBody = context.Response.Body;
                await using var ms = new MemoryStream(256 * 1024);
                context.Response.Body = ms;
                try
                {
                    await next(context);
                }
                finally
                {
                    context.Response.Body = originalBody;
                }

                cached = ms.ToArray();
                if (context.Response.StatusCode == StatusCodes.Status200OK && cached.Length > 0)
                    Volatile.Write(ref cachedOpenApiV1, cached);

                context.Response.ContentLength = cached.Length;
                await originalBody.WriteAsync(cached, context.RequestAborted);
                return;
            }
        }
        finally
        {
            openApiGate.Release();
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = cached.Length;
        await context.Response.Body.WriteAsync(cached, context.RequestAborted);
        return;
    }

    await next(context);
});

app.MapOpenApi("/openapi/{documentName}.json");
app.MapScalarApiReference("/docs", options =>
{
    options.WithTitle("decisao.net Core API")
           .WithOpenApiRoutePattern("/openapi/{documentName}.json");
});

// Feature route groups
app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapAuthParityEndpoints();
app.MapCompanyParityEndpoints();
app.MapUsersEndpoints();
app.MapUsersParityEndpoints();
app.MapRegistersEndpoints();
app.MapPartnersEndpoints();
app.MapProductsEndpoints();
app.MapStockEndpoints();
app.MapStockDocumentsEndpoints();
app.MapPurchasesEndpoints();
app.MapPurchasesParityEndpoints();
app.MapSalesEndpoints();
app.MapSalesParityEndpoints();
app.MapCashSessionsEndpoints();
app.MapServiceOrdersEndpoints();
app.MapServiceOrdersParityEndpoints();
app.MapContractsEndpoints();
app.MapFinanceEndpoints();
app.MapDashboardEndpoints();
app.MapReportsEndpoints();
app.MapUtilEndpoints();
app.MapFiscalEndpoints();
app.MapFiscalDocumentEndpoints();
app.MapFiscalParityEndpoints();
app.MapSyncEndpoints();
app.MapSupportAndContactEndpoints();
app.MapBillingEndpoints();
app.MapBillingParityEndpoints();
app.MapPlatformEndpoints();
app.MapPlatformParityEndpoints();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Core.Host");
if (isSeedDemo && demoOptions is not null)
{
    Environment.ExitCode = await CliCommands.RunSeedDemoAsync(app, demoOptions, settings);
    return;
}

await CoreMetrics.ServeAsync(settings.MetricsAddr, app.Lifetime, startupLogger);
ApiLog.ApiStarting(startupLogger, settings.Port);

await app.RunAsync();

public partial class Program;
