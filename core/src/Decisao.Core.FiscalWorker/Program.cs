using Decisao.Core.FiscalWorker.Services;

var builder = WebApplication.CreateBuilder(args);

var port = int.TryParse(Environment.GetEnvironmentVariable("FISCAL_WORKER_PORT"), out var p) ? p : 8085;
var sharedSecret = (Environment.GetEnvironmentVariable("FISCAL_WORKER_SECRET") ?? string.Empty).Trim();

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(port);
});

builder.Services.AddSingleton<UnimakeNfeService>();

var app = builder.Build();

// Local internal secret guard (when configured)
if (!string.IsNullOrEmpty(sharedSecret))
{
    app.Use(async (ctx, next) =>
    {
        if (!ctx.Request.Headers.TryGetValue("X-Fiscal-Worker-Secret", out var provided) ||
            !string.Equals(provided.FirstOrDefault(), sharedSecret, StringComparison.Ordinal))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        await next(ctx);
    });
}

var internalGroup = app.MapGroup("/internal");

internalGroup.MapGet("/health", () =>
    Results.Ok(new { status = "UP", engine = "Unimake.DFe (JIT Worker)" }));

internalGroup.MapPost("/nfe/status", (SefazStatusRequest req, UnimakeNfeService service) =>
    Results.Ok(service.CheckStatus(req)));

internalGroup.MapPost("/nfe/emit", (EmitNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Emit(req)));

internalGroup.MapPost("/nfe/cancel", (CancelNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Cancel(req)));

internalGroup.MapPost("/nfe/cce", (CceNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.SendCartaCorrecao(req)));

internalGroup.MapPost("/nfe/inutilizar", (InutilizarNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Inutilizar(req)));

app.Run();
