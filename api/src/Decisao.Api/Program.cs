using Decisao.Api.Auth;
using Decisao.Api.Core;
using Decisao.Api.Dashboard;
using Decisao.Api.Demo;
using Decisao.Api.Finance;
using Decisao.Api.Mail;
using Decisao.Api.Purchases;
using Decisao.Api.Registers;
using Decisao.Api.Reports;
using Decisao.Api.Sales;
using Decisao.Api.Service;
using Decisao.Api.Stock;
using Decisao.Api.Users;
using Decisao.Api.Util;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Scalar.AspNetCore;

// seed-demo [options]: makes a demonstration company through the API itself, on the loopback,
// and exits (Demo/DemoSeed.cs); without the jobs, so no e-mail of it is sent
var demo = args is ["seed-demo", ..] ? DemoOptions.Parse(args[1..]) : null;
var builder = WebApplication.CreateBuilder(demo is null ? args : []);
if (demo is not null)
{
    builder.Configuration["JOBS_ENABLED"] = "false";
    builder.WebHost.UseUrls("http://127.0.0.1:0");
}
var settings = Settings.From(builder.Configuration);
builder.Services.AddSingleton(settings);

// ---- database: one data source; AppDb filters the company rows by tenant_id
var data = new NpgsqlDataSourceBuilder(new NpgsqlConnectionStringBuilder(settings.DatabaseUrl)
{
    MaxPoolSize = settings.DatabaseMaxConnections,
    Timeout = (int)settings.DatabaseAcquisitionTimeout.TotalSeconds,
    // The connections keep no state of a request, so the pool does not DISCARD ALL them on
    // each return (EF returns them after every query), and the frequent statements stay
    // prepared, as pgjdbc does after 5 uses
    NoResetOnClose = true,
    MaxAutoPrepare = 100,
    AutoPrepareMinUsages = 5,
}.ConnectionString).EnableDynamicJson().Build();
builder.Services.AddSingleton(data);
builder.Services.AddScoped<Tenant>();
builder.Services.AddDbContext<AppDb>((services, options) => AppDbOptions.Configure(options, data));

// ---- security, storage, mail, lookups
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<Accesses>();
builder.Services.AddScoped<Current>();
builder.Services.AddSingleton<Jwt>();
builder.Services.AddSingleton<Passwords>();
builder.Services.AddSingleton<ImageProcessor>();
if (settings.StorageBackend == "memory")
{
    builder.Services.AddSingleton<IStorage, MemoryStorage>();
}
else
{
    builder.Services.AddSingleton<IStorage, S3Storage>();
}
builder.Services.AddSingleton<Images>();
if (settings.MailMock)
{
    builder.Services.AddSingleton<IMailer, MockMailer>();
}
else
{
    builder.Services.AddSingleton<IMailer, SmtpMailer>();
}
builder.Services.AddSingleton<MailWorker>();
builder.Services.AddSingleton<ReportRenderer>();
builder.Services.AddHttpClient<Lookups>(client => client.Timeout = TimeSpan.FromSeconds(5));
if (settings.JobsEnabled)
{
    builder.Services.AddHostedService<Jobs>();
}

builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins(settings.AdminUrl, settings.WebUrl)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Link", "X-Total-Count", "X-Request-Id", "Content-Disposition", "Retry-After")));
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ["application/json", "application/problem+json", "text/csv"];
});
// The OpenAPI schemas follow the JSON the API writes (Core.Http.Json with Json.Api)
builder.Services.ConfigureHttpJsonOptions(options => Json.ConfigureHttp(options.SerializerOptions));
builder.Services.AddOpenApi(ApiDocs.Configure);
builder.Services.AddProblemDetails();

var app = builder.Build();
Images.Instance = app.Services.GetRequiredService<Images>();

if (settings.MigrateAtStart)
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDb>().Database.MigrateAsync();
}

app.UseResponseCompression();
app.UseMiddleware<ProblemMiddleware>();
app.UseBodyLimit(settings.MaxBodyBytes);
if (builder.Configuration.GetValue("CORS_ENABLED", false))
{
    app.UseCors();
}
app.UseMiddleware<Authentication>();
app.UseStatusCodePages(ProblemMiddleware.StatusPages);

app.MapOpenApi("/openapi/{documentName}.json");
app.MapScalarApiReference("/docs", options => options.WithTitle("API Reference").WithOpenApiRoutePattern("/openapi/{documentName}.json"));

// ---- health (the paths of the Quarkus API)
app.MapGet("/q/health/live", () => Results.Json(new { status = "UP", checks = Array.Empty<object>() }));
app.MapGet("/q/health/ready", Health.Ready);
app.MapGet("/q/health", Health.Ready);

// ---- the API
AuthEndpoints.Map(app);
UserEndpoints.Map(app);
InvitationEndpoints.Map(app);
PermissionEndpoints.Map(app);
Resource<Role>.Map<RoleResource>(app, "/v1/roles");

Resource<Store>.Map<StoreResource>(app, "/v1/stores");
Resource<Unit>.Map<UnitResource>(app, "/v1/units");
Resource<Brand>.Map<BrandResource>(app, "/v1/brands");
Resource<Color>.Map<ColorResource>(app, "/v1/colors");
Resource<ProductCategory>.Map<ProductCategoryResource>(app, "/v1/product-categories");
Resource<PaymentMethod>.Map<PaymentMethodResource>(app, "/v1/payment-methods");
Resource<PaymentTerm>.Map<PaymentTermResource>(app, "/v1/payment-terms");
Resource<Partner>.Map<PartnerResource>(app, "/v1/partners");
Resource<Product>.Map<ProductResource>(app, "/v1/products");

Resource<Warehouse>.Map<WarehouseResource>(app, "/v1/warehouses");
StockEndpoints.Map(app);
Resource<StockTransfer>.Map<StockTransferResource>(app, "/v1/stock/transfers");
Resource<InventoryCount>.Map<InventoryCountResource>(app, "/v1/inventory-counts");

Resource<CostCenter>.Map<CostCenterResource>(app, "/v1/cost-centers");
Resource<FinancialAccount>.Map<FinancialAccountResource>(app, "/v1/financial-accounts");
Resource<FinancialCategory>.Map<FinancialCategoryResource>(app, "/v1/financial-categories");
Resource<FinancialTitle>.Map<FinancialTitleResource>(app, "/v1/financial-titles");
InstallmentEndpoints.Map(app);
TransactionEndpoints.Map(app);
Resource<FinancialTransfer>.Map<FinancialTransferResource>(app, "/v1/financial-transfers");

CashSessionEndpoints.Map(app);
Resource<SalesOrder>.Map<SalesOrderResource>(app, "/v1/sales-orders");
Resource<PurchaseOrder>.Map<PurchaseOrderResource>(app, "/v1/purchase-orders");
Resource<PurchaseReceipt>.Map<PurchaseReceiptResource>(app, "/v1/purchase-receipts");
Resource<ServiceOrder>.Map<ServiceOrderResource>(app, "/v1/service-orders");

DashboardEndpoints.Map(app);
ReportEndpoints.Map(app);
UtilEndpoints.Map(app);

if (demo is not null)
{
    return await DemoCommand.Run(app, demo);
}
app.Run();
return 0;

// For WebApplicationFactory in the tests
public partial class Program;
