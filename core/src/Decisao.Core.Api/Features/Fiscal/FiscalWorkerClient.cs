using Decisao.Core.Signing;
using Decisao.Core.Municipal;
using System.Diagnostics;
using System.Net.Http.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Logging;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

// Repetir um POST após timeout pode emitir o mesmo documento duas vezes.
public sealed class FiscalWorkerClient
{
    public const string HealthClientName = "FiscalWorkerHealth";
    private static readonly TimeSpan HealthCacheTtl = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AppSettings _settings;
    private readonly ILogger<FiscalWorkerClient> _logger;
    // Static: a typed HttpClient is created again for each request, so a cache in instance fields
    // never hit and every /health called the worker.
    private static readonly SemaphoreSlim _pingGate = new(1, 1);
    private static long _lastPingTimestamp;
    private static int _lastPingOk;

    public FiscalWorkerClient(
        HttpClient http,
        IHttpClientFactory httpClientFactory,
        AppSettings settings,
        ILogger<FiscalWorkerClient> logger)
    {
        _http = http;
        _httpClientFactory = httpClientFactory;
        _settings = settings;
        _logger = logger;
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_settings.FiscalWorkerUrl) || string.IsNullOrWhiteSpace(_settings.FiscalWorkerSecret))
            return false;

        var lastTs = Volatile.Read(ref _lastPingTimestamp);
        if (lastTs != 0 && Stopwatch.GetElapsedTime(lastTs) < HealthCacheTtl)
            return Volatile.Read(ref _lastPingOk) == 1;

        await _pingGate.WaitAsync(ct);
        try
        {
            lastTs = Volatile.Read(ref _lastPingTimestamp);
            if (lastTs != 0 && Stopwatch.GetElapsedTime(lastTs) < HealthCacheTtl)
                return Volatile.Read(ref _lastPingOk) == 1;

            var ok = false;
            try
            {
                var healthClient = _httpClientFactory.CreateClient(HealthClientName);
                using var req = CreateRequest(HttpMethod.Get, "/internal/health");
                using var resp = await healthClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                ok = resp.IsSuccessStatusCode;
            }
            catch
            {
                ok = false;
            }

            Volatile.Write(ref _lastPingOk, ok ? 1 : 0);
            Volatile.Write(ref _lastPingTimestamp, Stopwatch.GetTimestamp());
            return ok;
        }
        finally
        {
            _pingGate.Release();
        }
    }

    public Task<WorkerSefazStatusResponse> CheckSefazStatusAsync(WorkerSefazStatusRequest payload, CancellationToken ct = default) =>
        PostJsonAsync(
            "/internal/nfe/status",
            payload,
            AppJsonContext.Default.WorkerSefazStatusRequest,
            AppJsonContext.Default.WorkerSefazStatusResponse,
            "CheckSefazStatus",
            ct);

    public Task<SimulationReply> SimulateAsync(SimulationJob job, CancellationToken ct) =>
        PostJsonAsync("/internal/nfce/simulation", job, AppJsonContext.Default.SimulationJob,
            AppJsonContext.Default.SimulationReply, "SimulateNfce", ct);

    public Task<CertificateVerdict> CheckCertificateAsync(CertificateCheck check, CancellationToken ct) =>
        PostJsonAsync("/internal/nfce/certificate", check, AppJsonContext.Default.CertificateCheck,
            AppJsonContext.Default.CertificateVerdict, "CheckCertificate", ct);

    public Task<SigningResult> SignAsync(SigningJob job, CancellationToken ct) =>
        PostJsonAsync("/internal/nfce/sign", job, AppJsonContext.Default.SigningJob,
            AppJsonContext.Default.SigningResult, "SignNfce", ct);

    public Task<WorkerEmitNfeResponse> QueryInvoiceAsync(WorkerInvoiceQuery query, CancellationToken ct) =>
        PostJsonAsync("/internal/nfe/query", query, AppJsonContext.Default.WorkerInvoiceQuery,
            AppJsonContext.Default.WorkerEmitNfeResponse, "QueryInvoice", ct);

    public Task<WorkerEmitNfeResponse> EmitNfeAsync(WorkerEmitNfeRequest payload, CancellationToken ct = default) =>
        PostJsonAsync(
            "/internal/nfe/emit",
            payload,
            AppJsonContext.Default.WorkerEmitNfeRequest,
            AppJsonContext.Default.WorkerEmitNfeResponse,
            "EmitNfe",
            ct);

    public Task<WorkerFiscalEventResponse> CancelNfeAsync(WorkerCancelNfeRequest payload, CancellationToken ct = default) =>
        PostJsonAsync(
            "/internal/nfe/cancel",
            payload,
            AppJsonContext.Default.WorkerCancelNfeRequest,
            AppJsonContext.Default.WorkerFiscalEventResponse,
            "CancelNfe",
            ct);

    public Task<WorkerFiscalEventResponse> SendCartaCorrecaoAsync(WorkerCceNfeRequest payload, CancellationToken ct = default) =>
        PostJsonAsync(
            "/internal/nfe/cce",
            payload,
            AppJsonContext.Default.WorkerCceNfeRequest,
            AppJsonContext.Default.WorkerFiscalEventResponse,
            "CartaCorrecao",
            ct);

    public Task<WorkerFiscalEventResponse> InutilizarAsync(WorkerInutilizarNfeRequest payload, CancellationToken ct = default) =>
        PostJsonAsync(
            "/internal/nfe/inutilizar",
            payload,
            AppJsonContext.Default.WorkerInutilizarNfeRequest,
            AppJsonContext.Default.WorkerFiscalEventResponse,
            "Inutilizar",
            ct);

    public Task<MunicipalCity> CityAsync(int ibge, CancellationToken ct) =>
        PostJsonAsync("/internal/nfse/city", new CityQuery(ibge), AppJsonContext.Default.CityQuery,
            AppJsonContext.Default.MunicipalCity, "City", ct);

    public Task<MunicipalResult> MunicipalAsync(MunicipalRequest request, CancellationToken ct) =>
        PostJsonAsync("/internal/nfse/execute", request, AppJsonContext.Default.MunicipalRequest,
            AppJsonContext.Default.MunicipalResult, request.Action, ct);

    internal void RequireConfigured()
    {
        if (string.IsNullOrEmpty(_settings.FiscalWorkerUrl) || string.IsNullOrWhiteSpace(_settings.FiscalWorkerSecret))
            throw ProblemException.Unavailable("fiscal_worker_unavailable", "Worker fiscal indisponível",
                "Configure o endereço e o segredo do worker fiscal.");
    }

    private async Task<TResp> PostJsonAsync<TReq, TResp>(
        string path,
        TReq payload,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<TReq> reqTypeInfo,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<TResp> respTypeInfo,
        string operation,
        CancellationToken ct)
    {
        RequireConfigured();
        try
        {
            using var req = CreateRequest(HttpMethod.Post, path);
            req.Content = JsonContent.Create(payload, reqTypeInfo);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw ProblemException.Unavailable(
                    "fiscal_worker_error",
                    "Falha no worker fiscal local",
                    $"O worker local fiscal respondeu HTTP {(int)resp.StatusCode} em {operation}.");
            }

            var result = await resp.Content.ReadFromJsonAsync(respTypeInfo, ct);
            return result ?? throw ProblemException.Unavailable("fiscal_worker_error", "Resposta inválida do worker fiscal", "Resposta vazia do worker local.");
        }
        catch (ProblemException)
        {
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            ApiLog.FiscalWorkerFailed(_logger, ex, operation);
            throw ProblemException.Unavailable(
                "fiscal_worker_unavailable",
                "Worker fiscal local indisponível",
                "Não foi possível conectar ao Decisao.Core.FiscalWorker para operação fiscal.");
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        var req = new HttpRequestMessage(method, relativePath);
        if (!string.IsNullOrEmpty(_settings.FiscalWorkerSecret))
            req.Headers.Add("X-Fiscal-Worker-Secret", _settings.FiscalWorkerSecret);
        return req;
    }
}
