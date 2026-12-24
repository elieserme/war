using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

public sealed class CrudJsonTests
{
    private sealed class DeferredStream : MemoryStream
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Release.Task.WaitAsync(cancellationToken);
            await base.WriteAsync(buffer, cancellationToken);
        }
    }

    [Fact]
    public async Task ReusedWriterStartsCleanAfterFailedSerialization()
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        using var stream = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Response.Body = stream;
        context.Request.Method = "GET";
        var caller = new CallerContext(Guid.NewGuid(), "", "", Guid.NewGuid(), null,
            new MembershipAccess(true, true, false, [], [], []));
        var record = new CrudRecord(ProductsEndpoints.ProductSpec) { Id = Guid.NewGuid() };
        record.Set("name", "Produto");
        record.Set("costPrice", "invalid");
        await Assert.ThrowsAsync<InvalidCastException>(() =>
            GenericCrudEngine.WriteRecordResult(caller, record, services).ExecuteAsync(context));
        Assert.Equal(0, stream.Length);
        for (var i = 1; i <= 3; i++)
        {
            stream.SetLength(0);
            record.Set("costPrice", (decimal)i);
            await GenericCrudEngine.WriteRecordResult(caller, record, services).ExecuteAsync(context);
            Assert.Equal($"{i}.0000", (string?)JsonNode.Parse(stream.ToArray())!["costPrice"]);
        }
    }

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    public async Task PendingWritesKeepTheirOwnPayload(int status)
    {
        using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        using var delayed = new DeferredStream();
        using var immediate = new MemoryStream();
        var first = new DefaultHttpContext { RequestServices = services };
        first.Response.Body = delayed;
        first.Request.Method = "GET";
        var second = new DefaultHttpContext { RequestServices = services };
        second.Response.Body = immediate;
        second.Request.Method = "GET";

        var owner = new CallerContext(Guid.NewGuid(), "", "", Guid.NewGuid(), null,
            new MembershipAccess(true, true, false, [], [], []));
        var seller = owner with { Access = owner.Access with { Owner = false } };
        var product = new CrudRecord(ProductsEndpoints.ProductSpec) { Id = Guid.NewGuid() };
        product.Set("name", "Produto");
        product.Set("costPrice", 123.4567m);

        var pending = GenericCrudEngine.WriteRecordResult(owner, product, services, status).ExecuteAsync(first);
        try
        {
            Assert.False(pending.IsCompleted);
            await GenericCrudEngine.WriteRecordsResult(seller, [product], services).ExecuteAsync(second);
            Assert.Null(JsonNode.Parse(immediate.ToArray())![0]!["costPrice"]);
        }
        finally
        {
            delayed.Release.SetResult();
            await pending;
        }

        Assert.Equal(status, first.Response.StatusCode);
        Assert.Equal(delayed.Length, first.Response.ContentLength);
        Assert.Equal("123.4567", (string?)JsonNode.Parse(delayed.ToArray())!["costPrice"]);
    }
}
