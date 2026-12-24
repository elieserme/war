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
using Decisao.Core.Api.Migrations;
using Npgsql;
using Scalar.AspNetCore;

var fiscalCommand = args.Length > 0 && args[0] is "simulate-nfce" or "check-nfce-reservation" or "check-fiscal-key" or "rotate-fiscal-key";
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

var builder = WebApplication.CreateSlimBuilder(isSeedDemo || isPlatformOperator || fiscalCommand ? [] : args);

if (!isSeedDemo && !isPlatformOperator && !fiscalCommand)
    QuestReport.Configure(Environment.GetEnvironmentVariable("QUESTPDF_LICENSE"), builder.Environment.IsDevelopment());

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
    {
        options.Listen(IPAddress.Loopback, 0);
    }
    else
    {
        options.ListenAnyIP(settings.Port, listen =>
        {
            if (settings.TlsCertFile.Length > 0)
            {
                listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1AndHttp2;
                listen.UseHttps(new TlsListener(settings).Options());
            }
            else
            {
                listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
            }
        });
    }
});

// Zero-reflection JSON serializer context
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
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

// Core singletons (NpgsqlDataSource + Security + Local Fiscal)
builder.Services.AddOpenApi("v1");
builder.Services.AddSingleton<OpenApiFile>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<OpenApiFile>());
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(_ =>
{
    var dsBuilder = new NpgsqlDataSourceBuilder(settings.BuildNpgsqlConnectionString());
    return dsBuilder.Build();
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<DbSession>();
builder.Services.AddSingleton(_ => new PasswordHasher(settings.PasswordHashMaxConcurrent));
builder.Services.AddSingleton(_ =>
    File.Exists(settings.JwtPublicKeyLocation)
        ? JwtService.FromSettings(settings)
        : JwtService.CreateEphemeral(settings.JwtIssuer, settings.JwtAudience));
builder.Services.AddSingleton(_ => SecretSealer.FromSettings(settings));
builder.Services.AddTransient<LocalNfseService>();
builder.Services.AddSingleton<Changes>();
builder.Services.AddHostedService<ChangeListener>();
builder.Services.AddHostedService<PushService>();
builder.Services.AddCoreCompression();

if (settings.MailMock)
    builder.Services.AddSingleton<IMailer, MockMailer>();
else
    builder.Services.AddSingleton<IMailer, SmtpMailer>();

if (settings.JobsEnabled)
{
    builder.Services.AddHostedService<ApiBackgroundJobs>();
    if (settings.MailMock || !string.IsNullOrWhiteSpace(settings.SmtpHost))
        builder.Services.AddHostedService<MailOutbox>();
}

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
    if (!string.IsNullOrEmpty(settings.FiscalWorkerUrl))
        client.BaseAddress = new Uri(settings.FiscalWorkerUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

// Fast no-retry HTTP client for /health probe of the fiscal worker
builder.Services.AddHttpClient(FiscalWorkerClient.HealthClientName, client =>
{
    if (!string.IsNullOrEmpty(settings.FiscalWorkerUrl))
        client.BaseAddress = new Uri(settings.FiscalWorkerUrl);
    client.Timeout = TimeSpan.FromMilliseconds(250);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

var app = builder.Build();

if (fiscalCommand)
{
    var reservation = args[0] == "check-nfce-reservation";
    Guid documentId = default;
    if (!app.Environment.IsDevelopment() || Environment.GetEnvironmentVariable("FISCAL_SIMULATOR") != "true" ||
        args.Length != (reservation ? 3 : 2) || (reservation && !Guid.TryParse(args[2], out documentId)) ||
        !Guid.TryParse(args[1], out var storeId) || !Console.IsInputRedirected)
    {
        Console.Error.WriteLine($"{args[0]} requires Development, FISCAL_SIMULATOR=true, a store UUID{(reservation ? " and a document UUID" : "")} and a test token on stdin.");
        Environment.ExitCode = 2;
        return;
    }

    try
    {
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.Headers.Authorization = "Bearer " + await Console.In.ReadLineAsync();
        var caller = await AuthHelpers.AuthenticateAsync(context);
        var db = app.Services.GetRequiredService<DbSession>();
        if (reservation)
        {
            Console.WriteLine(await SignNfce.CheckReservationAsync(caller, storeId, documentId, db, settings,
                app.Services.GetRequiredService<FiscalWorkerClient>(), CancellationToken.None));
            return;
        }
        if (args[0] != "simulate-nfce")
        {
            var replacement = args[0] == "rotate-fiscal-key"
                ? Environment.GetEnvironmentVariable("FISCAL_A1_NEXT_KEY") ?? "" : null;
            var count = await new FiscalKeyRehearsal(db).RunAsync(caller, storeId, settings.FiscalA1Key,
                replacement, CancellationToken.None);
            Console.WriteLine($"records={count}");
            return;
        }
        var processor = new SimulateNfceDispatch(db,
            app.Services.GetRequiredService<FiscalWorkerClient>(), settings);
        Console.WriteLine(await processor.ProcessNextAsync(caller, storeId, CancellationToken.None));
    }
    catch (ProblemException ex)
    {
        Console.Error.WriteLine(ex.Code);
        Environment.ExitCode = 1;
    }
    return;
}

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Core.Host");
if (!isPlatformOperator && !isSeedDemo)
{
    var migrationConnection = Environment.GetEnvironmentVariable("CORE_MIGRATIONS_CONNECTION");
    var applied = CoreMigrator.Upgrade(string.IsNullOrWhiteSpace(migrationConnection)
        ? settings.BuildNpgsqlConnectionString() : migrationConnection);
    startupLogger.LogInformation("Applied {Count} database migration(s).", applied);
}

await PermissionCatalog.SyncPermissionsAsync(app.Services.GetRequiredService<DbSession>(), startupLogger);

if (isPlatformOperator)
{
    Environment.ExitCode = await CliCommands.RunPlatformOperatorAsync(app.Services, args[1..]);
    return;
}

CoreMetrics.Use(app);

app.UseResponseCompression();
app.UseCoreApiMiddlewares(hasTls: !string.IsNullOrEmpty(settings.TlsCertFile));
if (settings.CorsEnabled && settings.AllowedCorsOrigins().Length > 0)
    app.UseCors();

app.MapGet("/openapi/v1.json", app.Services.GetRequiredService<OpenApiFile>().Serve).ExcludeFromDescription();
app.MapScalarApiReference("/docs", options =>
{
    options.WithTitle("decisao.net API")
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

if (isSeedDemo && demoOptions is not null)
{
    Environment.ExitCode = await CliCommands.RunSeedDemoAsync(app, demoOptions, settings);
    return;
}

await CoreMetrics.ServeAsync(settings.MetricsAddr, app.Lifetime, startupLogger);
ApiLog.ApiStarting(startupLogger, settings.Port);

await app.RunAsync();

public partial class Program;
