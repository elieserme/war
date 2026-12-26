using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class FiscalDocumentTests(ApiFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostCorrectionResponseReusesThePendingSequenceAndStopsAfterRegistration(bool failXml)
    {
        using var worker = new EventWorker { LoseResponse = true };
        await using var api = await Start(worker, failXml);
        var (owner, id) = await AuthorizedInvoice(api);
        var body = new { text = "Correção de dados adicionais" };
        (await api.Post($"/v1/fiscal-documents/{id}/correction", body, owner))
            .Problem(503, "fiscal_worker_unavailable");
        Assert.Single(worker.Calls);

        var eventId = await api.Scalar<Guid>("select id from fiscal_event where document_id = $1 and status = 'pending'", id);
        Assert.NotEqual(Guid.Empty, eventId);
        var refresh = $"/v1/fiscal-events/{eventId}/refresh";
        worker.LoseResponse = false;
        for (var i = 0; i < 2; i++)
        {
            var result = (await api.Post(refresh, null, owner)).Expect(200);
            Assert.Equal("registered", result.S("status"));
            Assert.Equal("1", result.S("sequence"));
            Assert.Equal("simulated", result.S("protocol"));
        }
        Assert.Equal(2, worker.Calls.Count);
        Assert.All(worker.Calls, call => Assert.Equal(("/internal/nfe/cce", 1, body.text), call));
        var download = await api.Get($"/v1/fiscal-events/{eventId}/xml", owner);
        if (failXml)
            Assert.Equal(404, download.Status);
        else
            Assert.Equal("cce-1.xml", download.Expect(200).S("fileName"));
        Assert.Equal(1L, await api.Scalar<long>("select count(*) from fiscal_event where document_id = $1", id));
    }

    [Fact]
    public async Task OnlyApprovedCancellationChangesTheInvoiceAndRepeatsDoNotReachTheWorker()
    {
        using var worker = new EventWorker { Approved = false };
        await using var api = await Start(worker);
        var (owner, id) = await AuthorizedInvoice(api);
        var path = $"/v1/fiscal-documents/{id}";
        var body = new { reason = "Operação cancelada pelo cliente" };
        (await api.Post(path + "/cancel", body, owner)).Problem(422, "fiscal_rejected");
        Assert.Equal("authorized", (await api.Get(path, owner)).Expect(200).S("status"));

        worker.Approved = true;
        var cancelled = (await api.Post(path + "/cancel", body, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal(body.reason, cancelled.S("cancelReason"));
        (await api.Post(path + "/cancel", body, owner)).Problem(409, "invalid_status");
        Assert.Equal(2, worker.Calls.Count);
        Assert.All(worker.Calls, call => Assert.Equal("/internal/nfe/cancel", call.Path));
    }

    [Fact]
    public async Task RegisteredInutilizationBlocksOverlappingRangesBeforeDispatch()
    {
        using var worker = new EventWorker();
        await using var api = await Start(worker);
        var (owner, _) = await AuthorizedInvoice(api);
        await api.Exec("""
            insert into fiscal_settings (tenant_id, company_uuid, nfe_enabled, nfe_next_number_homologacao)
            select tenant_id, company_uuid, true, 10 from company where id = $1
            on conflict (company_uuid) do update set nfe_enabled = true, nfe_next_number_homologacao = 10
            """, owner.CompanyId);
        const string path = "/v1/fiscal/inutilizations";
        var body = new { model = "nfe", series = 1, start = 2, end = 4, reason = "Numeração sem emissão" };
        var result = (await api.Post(path, body, owner)).Expect(201);
        Assert.Equal("registered", result.S("status"));
        Assert.Equal("simulated", result.S("protocol"));
        (await api.Post(path, body with { start = 4, end = 6 }, owner)).Invalid("start");
        Assert.Equal("/internal/nfe/inutilizar", Assert.Single(worker.Calls).Path);
    }

    private Task<TestApi> Start(EventWorker worker, bool failXml = false) =>
        fixture.Start(false, services =>
        {
            services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker);
            if (failXml) services.AddSingleton<IFileStorage>(new FailingXmlStorage());
        },
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", Guid.NewGuid().ToString());

    private static async Task<(Session Owner, Guid Id)> AuthorizedInvoice(TestApi api)
    {
        var owner = await api.SignUp("Fiscal", Values.NumericCnpj());
        var id = Guid.CreateVersion7();
        await api.Exec("""
            insert into fiscal_document (tenant_id, company_uuid, id, amount, kind, environment, request,
                source_type, source_code, source_id, status, access_key, verification_code, authorized_at, created_at)
            select tenant_id, company_uuid, $2, 10, 'nfe', 'homologacao', '{}',
                'sales_order', '1', gen_random_uuid(), 'authorized', repeat('1', 44), '123', now(), now()
            from company where id = $1
            """, owner.CompanyId, id);

        // The simulated worker needs only the vault contract, never a real certificate.
        var sealer = api.Services.GetRequiredService<SecretSealer>();
        var vault = sealer.SealString(JsonSerializer.Serialize(new { pfxBase64 = "", password = "" }));
        await api.Services.GetRequiredService<IFileStorage>().PutAsync(
            $"tenants/{owner.CompanyId}/fiscal/certificate.sealed", Encoding.UTF8.GetBytes(vault),
            "application/octet-stream", "no-store");
        return (owner, id);
    }

    private sealed class FailingXmlStorage : IFileStorage
    {
        private readonly MemoryFileStorage _files = new();

        public Task PutAsync(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct) =>
            contentType == "application/xml"
                ? throw new IOException("Simulated storage outage")
                : _files.PutAsync(key, data, contentType, cacheControl, ct);

        public Task<byte[]?> ReadAsync(string key, CancellationToken ct) => _files.ReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct) => _files.DeleteAsync(key, ct);
        public Task<bool> PingAsync(CancellationToken ct) => _files.PingAsync(ct);
        public string GetUrl(string key, TimeSpan ttl) => _files.GetUrl(key, ttl);
    }

    private sealed class EventWorker : HttpMessageHandler
    {
        public bool LoseResponse { get; set; }
        public bool Approved { get; set; } = true;
        public List<(string Path, int Sequence, string Text)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Calls.Add((request.RequestUri!.AbsolutePath,
                payload.TryGetProperty("sequenceNumber", out var sequence) ? sequence.GetInt32() : 0,
                payload.TryGetProperty("correctionText", out var text) ? text.GetString()! : ""));
            if (LoseResponse) throw new HttpRequestException("Simulated lost response");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { approved = Approved, statusCode = Approved ? 135 : 999,
                    reason = "Simulação", protocol = "simulated", rawReturnXml = "<simulation/>" })
            };
        }
    }
}
