using System.Net;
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
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using Scalar.AspNetCore;

var settings = AppSettings.FromEnvironment();

var builder = WebApplication.CreateSlimBuilder(args);

// Kestrel lean config with request limits matching Go API
builder.WebHost.UseKestrelHttpsConfiguration();
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = settings.MaxBodyBytes;
    options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(2);
    options.Limits.RequestHeadersTimeout = TimeSpan.FromMinutes(1);
    options.Listen(IPAddress.Any, settings.Port);
});

// Zero-reflection JSON serializer context
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonContext.Default);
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

app.UseCoreApiMiddlewares(hasTls: !string.IsNullOrEmpty(settings.TlsCertFile));
if (settings.CorsEnabled && settings.AllowedCorsOrigins().Length > 0)
    app.UseCors();

// OpenAPI JSON + Scalar interactive UI
app.MapOpenApi("/openapi/{documentName}.json");
app.MapScalarApiReference("/docs", options =>
{
    options.WithTitle("decisao.net Core API")
           .WithOpenApiRoutePattern("/openapi/{documentName}.json");
});

// Feature route groups
app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapUsersEndpoints();
app.MapRegistersEndpoints();
app.MapPartnersEndpoints();
app.MapProductsEndpoints();
app.MapStockEndpoints();
app.MapStockDocumentsEndpoints();
app.MapPurchasesEndpoints();
app.MapSalesEndpoints();
app.MapCashSessionsEndpoints();
app.MapServiceOrdersEndpoints();
app.MapContractsEndpoints();
app.MapFinanceEndpoints();
app.MapDashboardEndpoints();
app.MapReportsEndpoints();
app.MapUtilEndpoints();
app.MapFiscalEndpoints();
app.MapFiscalDocumentEndpoints();
app.MapSyncEndpoints();
app.MapSupportAndContactEndpoints();
app.MapBillingEndpoints();
app.MapPlatformEndpoints();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Decisao.Core.Host");
ApiLog.ApiStarting(startupLogger, settings.Port);

await app.RunAsync();

public partial class Program;
