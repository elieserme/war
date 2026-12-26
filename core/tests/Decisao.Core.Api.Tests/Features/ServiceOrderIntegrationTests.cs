using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class ServiceOrderTests
{
    [Fact]
    public async Task ThumbnailFailureRemovesTheOriginalAndLeavesNoAttachment()
    {
        var storage = new FailingThumbnailStorage();
        await using var api = await fixture.Start(false, services => services.AddSingleton<IFileStorage>(storage));
        var owner = await api.SignUp("Loja");
        var id = await CreateOrder(api, owner);
        var path = $"/v1/service-orders/{id}/attachments";

        (await api.Post(path, Uploads.Form(Uploads.Png(), "photo.png", "image/png"), owner)).Expect(500);

        Assert.Equal(2, storage.Uploads.Count);
        foreach (var key in storage.Uploads)
            Assert.Null(await storage.ReadAsync(key, CancellationToken.None));
        Assert.Empty((await api.Get(path, owner)).Expect(200).AsArray());
    }

    [Fact]
    public async Task ConcurrentPartsInvoicesReserveDistinctNumbersAndExcludeLabor()
    {
        using var worker = new InvoiceWorker();
        await using var api = await fixture.Start(false,
            services => services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker),
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", Guid.NewGuid().ToString());
        var owner = await api.SignUp("Loja", Values.NumericCnpj());
        var sealer = api.Services.GetRequiredService<SecretSealer>();
        var vault = sealer.SealString(JsonSerializer.Serialize(new { pfxBase64 = "", password = "" }));
        await api.Services.GetRequiredService<IFileStorage>().PutAsync(
            $"tenants/{owner.CompanyId}/fiscal/certificate.sealed", Encoding.UTF8.GetBytes(vault),
            "application/octet-stream", "no-store");

        var unit = (await api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var part = await api.Create(owner, "/v1/products", new { sku = "P", name = "Peça", unitId = unit, salePrice = "50" });
        var labor = await api.Create(owner, "/v1/products",
            new { sku = "S", name = "Serviço", kind = "service", unitId = unit, salePrice = "80" });
        var service = new { productId = labor, quantity = "1" };
        var product = new { productId = part, quantity = "2" };
        var onlyLabor = await CreateOrder(api, owner, service);
        (await api.Post($"/v1/service-orders/{onlyLabor}/nfe", new { }, owner)).Expect(400);

        var first = await CreateOrder(api, owner, product, service);
        var second = await CreateOrder(api, owner, product, service);
        var replies = await Task.WhenAll(
            api.Post($"/v1/service-orders/{first}/nfe", new { }, owner),
            api.Post($"/v1/service-orders/{second}/nfe", new { }, owner));
        var documents = replies.Select(reply => reply.Expect(202)).ToArray();
        (await api.Post($"/v1/service-orders/{first}/nfe", new { }, owner)).Problem(409, "fiscal_document_exists");
        Assert.Equal(["1", "2"], documents.Select(doc => doc.S("number")).Order().ToArray());
        foreach (var doc in documents)
        {
            Assert.Equal("authorized", doc.S("status"));
            Assert.Equal("homologacao", doc.S("environment"));
            Assert.Equal(100m, decimal.Parse(doc.S("amount"), CultureInfo.InvariantCulture));
        }
    }

    private static async Task<string> CreateOrder(TestApi api, Session owner, params object[] items)
    {
        var customerId = await api.Create(owner, "/v1/partners", new { personType = "individual", name = "Teste" });
        var storeId = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        return await api.Create(owner, "/v1/service-orders", new
        {
            customerId, storeId, reportedIssue = "Teste", equipments = new[] { new { equipmentType = "Teste" } }, items,
        });
    }

    private sealed class InvoiceWorker : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<WorkerEmitNfeRequest>(ct);
            Assert.NotNull(body);
            Assert.False(body.Production);
            Assert.Equal(55, body.Model);
            Assert.Single(XDocument.Parse(body.NfeXml).Descendants(), e => e.Name.LocalName == "det");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    accessKey = XDocument.Parse(body.NfeXml).Descendants().Single(x => x.Name.LocalName == "infNFe")
                        .Attribute("Id")!.Value[3..],
                    authorized = true, statusCode = 100, reason = "Simulação", protocol = "simulated", authorizedXml = "<simulation/>",
                }),
            };
        }
    }

    private sealed class FailingThumbnailStorage : IFileStorage
    {
        private readonly MemoryFileStorage _files = new();
        public List<string> Uploads { get; } = [];

        public async Task PutAsync(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct)
        {
            Uploads.Add(key);
            await _files.PutAsync(key, data, contentType, cacheControl, ct);
            if (Uploads.Count == 2) throw new IOException("Simulated thumbnail failure");
        }

        public Task<byte[]?> ReadAsync(string key, CancellationToken ct) => _files.ReadAsync(key, ct);
        public Task DeleteAsync(string key, CancellationToken ct) => _files.DeleteAsync(key, ct);
        public Task<bool> PingAsync(CancellationToken ct) => _files.PingAsync(ct);
        public string GetUrl(string key, TimeSpan ttl) => _files.GetUrl(key, ttl);
    }
}
