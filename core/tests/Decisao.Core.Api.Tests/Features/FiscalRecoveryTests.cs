using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class FiscalEmissionTests
{
    [Theory]
    [InlineData("nfe")]
    [InlineData("nfce")]
    public async Task LostAuthorizationResponseIsReconciledByKeyEvenAfterTimeout(string kind)
    {
        using var worker = new LostResponseWorker();
        await using var api = await Start(worker);
        var owner = await SetUpCompany(api);
        var manager = await api.Member(owner, "manager");
        var seller = await api.Member(owner, "seller");
        var path = await (await Sales(api, owner, kind))();
        (await api.Post(path, new { }, seller)).Problem(403, "forbidden");
        var first = api.Post(path, new { }, manager);
        await worker.Started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        var id = await api.Scalar<Guid>("select id from fiscal_document where access_key = $1 and status = 'pending'", worker.Key);
        Assert.NotEqual(Guid.Empty, id);
        try
        {
            (await api.Post(path, new { }, owner)).Problem(409, "fiscal_document_exists");
            var other = path[..path.LastIndexOf('/')] + (kind == "nfe" ? "/nfce" : "/nfe");
            (await api.Post(other, new { }, owner)).Problem(409, "fiscal_document_exists");
        }
        finally
        {
            worker.Release.TrySetResult();
        }
        (await first).Problem(503, "fiscal_worker_unavailable");

        await api.Exec("update fiscal_document set created_at = now() - interval '2 days' where id = $1", id);
        var refresh = $"/v1/fiscal-documents/{id}/refresh";
        Assert.Equal("pending", (await api.Post(refresh, null, manager)).Expect(200).S("status"));
        (await api.Post(path, new { }, manager)).Problem(409, "fiscal_document_exists");
        var confirmed = (await api.Post(refresh, null, manager)).Expect(200);
        Assert.Equal("authorized", confirmed.S("status"));
        Assert.Equal(worker.Key, confirmed.S("accessKey"));
        Assert.Equal("authorized", (await api.Post(refresh, null, owner)).Expect(200).S("status"));
        Assert.Equal(1, worker.Emissions);
        Assert.Equal(2, worker.Queries);
    }

    [Fact]
    public async Task FiscalIssueDoesNotGrantAccessToAnUnassignedStore()
    {
        using var worker = new SimulatedWorker(55);
        await using var api = await Start(worker);
        var owner = await SetUpCompany(api);
        var path = await (await Sales(api, owner, "nfe"))();
        var other = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial 2" });
        var manager = await api.Member(owner, "manager");
        (await api.Put($"/v1/users/{await api.MemberId(owner, manager.Email)}",
            new { roleIds = new[] { await api.RoleId(owner, "manager") }, storeIds = new[] { other }, status = "active" }, owner)).Expect(200);
        (await api.Post(path, new { }, manager)).Problem(403, "store_forbidden");
        Assert.Equal(0, worker.Calls);
        var issued = (await api.Post(path, new { }, owner)).Expect(202);
        Assert.Equal("1", issued.S("number"));
        (await api.Post($"/v1/fiscal-documents/{issued.S("id")}/refresh", null, manager)).Problem(403, "store_forbidden");
    }

    private sealed class LostResponseWorker : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Key { get; private set; } = "";
        public int Emissions { get; private set; }
        public int Queries { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/internal/nfe/emit")
            {
                Emissions++;
                var invoice = await request.Content!.ReadFromJsonAsync<WorkerEmitNfeRequest>(ct);
                Assert.NotNull(invoice);
                Assert.False(invoice.Production);
                Key = XDocument.Parse(invoice.NfeXml).Descendants().Single(x => x.Name.LocalName == "infNFe")
                    .Attribute("Id")!.Value[3..];
                Started.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                throw new HttpRequestException("Simulated response loss");
            }

            Assert.Equal("/internal/nfe/query", request.RequestUri.AbsolutePath);
            var query = await request.Content!.ReadFromJsonAsync<WorkerInvoiceQuery>(ct);
            Assert.NotNull(query);
            Assert.Equal(Key, query.AccessKey);
            Assert.False(query.Production);
            var found = ++Queries == 2;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new WorkerEmitNfeResponse(found, found ? 100 : 217,
                    "Simulação", Key, found ? "verified" : null, null, null))
            };
        }
    }
}
