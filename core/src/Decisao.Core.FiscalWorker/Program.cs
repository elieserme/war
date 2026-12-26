using Decisao.Core.Municipal;
using Decisao.Core.FiscalWorker.Services;

var builder = WebApplication.CreateBuilder(args);

var port = int.TryParse(Environment.GetEnvironmentVariable("FISCAL_WORKER_PORT"), out var p) ? p : 8085;
var sharedSecret = (Environment.GetEnvironmentVariable("FISCAL_WORKER_SECRET") ?? string.Empty).Trim();

builder.WebHost.ConfigureKestrel(options =>
{
    if (Environment.GetEnvironmentVariable("FISCAL_WORKER_LISTEN_ANY") == "true")
        options.ListenAnyIP(port);
    else
        options.ListenLocalhost(port);
});

builder.Services.AddSingleton<UnimakeNfeService>();

var app = builder.Build();

app.Use(async (ctx, next) =>
{
    if (string.IsNullOrWhiteSpace(sharedSecret) ||
        !ctx.Request.Headers.TryGetValue("X-Fiscal-Worker-Secret", out var provided) ||
        provided.Count != 1 || !string.Equals(provided[0], sharedSecret, StringComparison.Ordinal))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next(ctx);
});

var internalGroup = app.MapGroup("/internal");

internalGroup.MapGet("/health", () =>
    Results.Ok(new { status = "UP", engine = "Unimake.DFe (JIT Worker)" }));

internalGroup.MapPost("/nfe/status", (SefazStatusRequest req, UnimakeNfeService service) =>
    Results.Ok(service.CheckStatus(req)));

if (app.Environment.IsDevelopment() && Environment.GetEnvironmentVariable("FISCAL_SIMULATOR") is "accept" or "lose-response")
{
    var simulator = new SimulatedNfceAuthority();
    var loseResponse = Environment.GetEnvironmentVariable("FISCAL_SIMULATOR") == "lose-response";
    internalGroup.MapPost("/nfce/simulation/cancel", (SimulatedCancellation request) =>
        simulator.Cancel(request.Job, request.Protocol) is { } result
            ? Results.Ok(result) : Results.Conflict());
    internalGroup.MapPost("/nfce/simulation", (Decisao.Core.Signing.SimulationJob job) =>
    {
        var reply = simulator.Exchange(job, Environment.GetEnvironmentVariable("FISCAL_A1_KEY"));
        if (loseResponse && job.Document != null && reply.Code == "100")
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        return Results.Ok(reply);
    });
}

internalGroup.MapPost("/nfce/certificate", (Decisao.Core.Signing.CertificateCheck check) =>
    Results.Ok(FiscalTrust.Check(check, Environment.GetEnvironmentVariable("FISCAL_A1_ROOTS_FILE"),
        Environment.GetEnvironmentVariable("FISCAL_A1_CRL_DIRECTORY"))));

internalGroup.MapPost("/nfce/sign", (Decisao.Core.Signing.SigningJob job) =>
    Results.Ok(LocalNfceSigner.Sign(job, Environment.GetEnvironmentVariable("FISCAL_A1_KEY"),
        Environment.GetEnvironmentVariable("FISCAL_A1_ROOTS_FILE"), Environment.GetEnvironmentVariable("FISCAL_A1_CRL_DIRECTORY"))));

internalGroup.MapPost("/nfe/query", (InvoiceQuery req, UnimakeNfeService service) =>
    Results.Ok(service.QueryInvoice(req)));

internalGroup.MapPost("/nfe/emit", (EmitNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Emit(req)));

internalGroup.MapPost("/nfe/cancel", (CancelNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Cancel(req)));

internalGroup.MapPost("/nfe/cce", (CceNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.SendCartaCorrecao(req)));

internalGroup.MapPost("/nfe/inutilizar", (InutilizarNfeRequest req, UnimakeNfeService service) =>
    Results.Ok(service.Inutilizar(req)));

internalGroup.MapPost("/nfse/city", (CityQuery req) => Results.Ok(MunicipalNfse.City(req)));
internalGroup.MapPost("/nfse/execute", MunicipalNfse.SendAsync);

app.Run();

internal sealed record SimulatedCancellation(Decisao.Core.Signing.SimulationJob Job, string Protocol);
