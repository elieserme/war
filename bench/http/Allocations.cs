#:sdk Microsoft.NET.Sdk.Web
#:project ../../core/src/Decisao.Core.Api/Decisao.Core.Api.csproj

using System.Buffers;
using System.Text.Json;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
using var app = builder.Build();
var services = app.Services;
var owner = new CallerContext(Guid.NewGuid(), "", "", Guid.NewGuid(), null,
    new MembershipAccess(true, true, false, [], [], []));
var product = new CrudRecord(ProductsEndpoints.ProductSpec) { Id = Guid.NewGuid() };
product.Set("name", "Produto");
product.Set("costPrice", 123.4567m);

var context = new DefaultHttpContext { RequestServices = services };
context.Request.Method = "GET";
context.Request.Host = new HostString("localhost");
context.Request.Scheme = "https";
context.Request.Path = "/v1/products";
context.Response.Body = Stream.Null;

var buffer = new ArrayBufferWriter<byte>(2048);
using var writer = new Utf8JsonWriter(buffer);
Measure("serialize", () =>
{
    GenericCrudEngine.WriteRecordJson(writer, owner, product, services);
    writer.Flush();
    writer.Reset();
    buffer.Clear();
});
Measure("result", () => GenericCrudEngine.WriteRecordResult(owner, product, services)
    .ExecuteAsync(context).GetAwaiter().GetResult());
context.Request.QueryString = new QueryString("?size=20");
Measure("first", () => PaginationHeaders.Apply(context, new(0, 20), 20));
context.Request.QueryString = new QueryString("?size=20&page=2&q=A%20B&x=1&x=2");
Measure("filtered", () => PaginationHeaders.Apply(context, new(2, 20), 100));

static void Measure(string name, Action action)
{
    const int count = 30_000;
    for (var i = 0; i < 3000; i++) action();
    var start = GC.GetAllocatedBytesForCurrentThread();
    for (var i = 0; i < count; i++) action();
    var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
    Console.WriteLine($"{name} {bytes / count} B/op");
}
