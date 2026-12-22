using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

public sealed class ClientDisconnectTests
{
    [Theory]
    [InlineData(true, 499)]
    [InlineData(false, 500)]
    public async Task OnlyClientDisconnectSkipsWritingProblemDetails(bool disconnected, int expected)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(new AppSettings());
        await using var app = builder.Build();
        app.UseCoreApiMiddlewares(false);
        app.Run(_ => throw new OperationCanceledException());
        var context = new DefaultHttpContext
        {
            RequestServices = app.Services,
            RequestAborted = new CancellationToken(disconnected)
        };
        using var body = new MemoryStream();
        context.Response.Body = body;
        await ((IApplicationBuilder)app).Build()(context);
        Assert.Equal(expected, context.Response.StatusCode);
        Assert.Equal(disconnected, body.Length == 0);
    }
}
