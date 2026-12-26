using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Decisao.Core.Api.Tests.Infrastructure;
using Decisao.Core.Municipal;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed partial class FiscalEmissionTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("nfe", 55)]
    [InlineData("nfce", 65)]
    public async Task DifferentSalesGetDistinctNumbersAndRetryDoesNotDispatchAgain(string kind, int model)
    {
        using var worker = new SimulatedWorker(model);
        await using var api = await Start(worker);
        var owner = await SetUpCompany(api);
        var createSale = await Sales(api, owner, kind);
        var first = await createSale();
        var second = await createSale();
        var responses = await Task.WhenAll(api.Post(first, new { }, owner), api.Post(second, new { }, owner));
        var documents = responses.Select(r => r.Expect(202)).ToArray();
        Assert.Equal(["1", "2"], documents.Select(d => d.S("number")).Order().ToArray());
        foreach (var doc in documents)
        {
            Assert.Equal(kind, doc.S("kind"));
            Assert.Equal("authorized", doc.S("status"));
            Assert.Equal("homologacao", doc.S("environment"));
            (await api.Get("/v1/fiscal-documents/" + doc.S("id"), owner)).Expect(200);
        }

        (await api.Post(first, new { }, owner)).Problem(409, "fiscal_document_exists");
        var saleId = documents[0].S("sourceId");
        var opposite = model == 55 ? "nfce" : "nfe";
        (await api.Post($"/v1/sales-orders/{saleId}/{opposite}", new { }, owner)).Problem(409, "fiscal_document_exists");
        var recovered = (await api.Get($"/v1/fiscal-documents?sourceId={saleId}&kind={kind}&size=5", owner)).Expect(200);
        Assert.Equal(documents[0].S("id"), Assert.Single(recovered.AsArray()).S("id"));
        Assert.Equal(2, worker.Calls);
        Assert.Equal("3", (await api.Post(await createSale(), new { }, owner)).Expect(202).S("number"));
    }

    [Fact]
    public async Task PendingServiceInvoiceDoesNotConsumeAnotherReceiptOnRetry()
    {
        using var worker = new SimulatedWorker(0);
        await using var api = await Start(worker);
        var owner = await SetUpCompany(api);
        var customerId = await api.Create(owner, "/v1/partners", new { personType = "individual", name = "Cliente" });
        var storeId = (await api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var productId = await api.Create(owner, "/v1/products",
            new { sku = "S", name = "Serviço", kind = "service", unitId, salePrice = "80" });
        async Task<string> Issue()
        {
            var id = await api.Create(owner, "/v1/service-orders", new
            {
                customerId, storeId, reportedIssue = "Teste", equipments = new[] { new { equipmentType = "Teste" } },
                items = new[] { new { productId, quantity = "1" } }
            });
            return $"/v1/service-orders/{id}/nfse";
        }

        var first = await Issue();
        var requests = await Task.WhenAll(api.Post(first, new { }, owner), api.Post(first, new { }, owner));
        Assert.Single(requests, r => r.Status == 409).Problem(409, "fiscal_document_exists");
        var doc = Assert.Single(requests, r => r.Status == 202).Expect(202);
        Assert.Equal("pending", doc.S("status"));
        Assert.Equal("1", doc.S("number"));
        (await api.Post(first, new { }, owner)).Problem(409, "fiscal_document_exists");
        var refreshed = (await api.Post($"/v1/fiscal-documents/{doc.S("id")}/refresh", null, owner)).Expect(200);
        Assert.Equal("authorized", refreshed.S("status"));
        Assert.Equal("900", refreshed.S("number"));
        Assert.Equal(1, worker.Calls);
        Assert.Equal("2", (await api.Post(await Issue(), new { }, owner)).Expect(202).S("number"));
    }

    private static async Task<Func<Task<string>>> Sales(TestApi api, Session owner, string kind)
    {
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "A", name = "Produto", unitId, salePrice = "50" });
        var storeId = (await api.Get("/v1/stores", owner)).Expect(200)[0].S("id");
        var warehouseId = (await api.Get("/v1/warehouses?isDefault=true", owner)).Expect(200)[0].S("id");
        (await api.Post("/v1/stock/adjustments", new
        {
            warehouseId, reason = "initial", items = new[] { new { productId, quantity = "5", unitCost = "10" } }
        }, owner)).Expect(201);
        return async () =>
        {
            var sale = await api.Create(owner, "/v1/sales-orders", new
            {
                storeId, items = new[] { new { productId, quantity = "1" } }
            });
            (await api.Post($"/v1/sales-orders/{sale}/confirm", null, owner)).Expect(200);
            return $"/v1/sales-orders/{sale}/{kind}";
        };
    }

    private Task<TestApi> Start(HttpMessageHandler worker) =>
        fixture.Start(false,
            services => services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker),
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", Guid.NewGuid().ToString());

    private static async Task<Session> SetUpCompany(TestApi api)
    {
        var owner = await api.SignUp("Loja", Values.NumericCnpj());
        var sealer = api.Services.GetRequiredService<SecretSealer>();
        var vault = sealer.SealString(JsonSerializer.Serialize(new { pfxBase64 = "", password = "" }));
        await api.Services.GetRequiredService<IFileStorage>().PutAsync(
            $"tenants/{owner.CompanyId}/fiscal/certificate.sealed", Encoding.UTF8.GetBytes(vault),
            "application/octet-stream", "no-store");
        return owner;
    }

    private sealed class SimulatedWorker(int model) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (model == 0)
            {
                Assert.Equal("/internal/nfse/execute", request.RequestUri!.AbsolutePath);
                var service = await request.Content!.ReadFromJsonAsync<MunicipalRequest>(ct);
                Assert.NotNull(service);
                if (service.Action == "query")
                {
                    Assert.Equal(1, service.RpsNumber);
                    Assert.Equal("RPS", service.RpsSeries);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new MunicipalResult(true, "900", "verified", "<simulation/>", []))
                    };
                }
                Interlocked.Increment(ref _calls);
                Assert.Equal("issue", service.Action);
                Assert.False(service.Production);
                Assert.Equal(80m, service.Amount);
                Assert.Equal(Calls, service.RpsNumber);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new MunicipalResult(false, null, null, null, [], Pending: true))
                };
            }

            Interlocked.Increment(ref _calls);
            Assert.Equal("/internal/nfe/emit", request.RequestUri!.AbsolutePath);
            var sale = await request.Content!.ReadFromJsonAsync<WorkerEmitNfeRequest>(ct);
            Assert.NotNull(sale);
            Assert.Equal(model, sale.Model);
            Assert.False(sale.Production);
            var envelope = XDocument.Parse(sale.NfeXml);
            XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
            Assert.Single(envelope.Descendants(ns + "det"));
            var invoice = Assert.Single(envelope.Descendants(ns + "infNFe"));
            var ide = invoice.Element(ns + "ide")!;
            Assert.Equal(sale.Model, (int)ide.Element(ns + "mod")!);
            Assert.Equal(sale.UfCode, (int)ide.Element(ns + "cUF")!);
            Assert.Equal("2", (string?)ide.Element(ns + "tpAmb"));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    accessKey = invoice.Attribute("Id")!.Value[3..],
                    authorized = true, statusCode = 100, reason = "Simulação", protocol = "simulated", authorizedXml = "<simulation/>"
                })
            };
        }
    }
}
