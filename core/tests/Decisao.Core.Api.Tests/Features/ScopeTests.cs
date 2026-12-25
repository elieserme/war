using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Database session transactions isolate tenant, actor, and connections cleanly.</summary>
[Collection("api")]
public sealed class ScopeTests(ApiFixture fixture)
{
    [Fact]
    public async Task AWriteTransactionHasItsTenantActorAndConnection()
    {
        var db = fixture.Api.Services.GetRequiredService<DbSession>();
        var actor = Guid.CreateVersion7();

        await using (var tx = await db.BeginWriteAsync("11222333000181", actor))
        {
            Assert.Equal("11222333000181", tx.TenantId);
            Assert.Equal(actor, tx.ActorId);
            var cmd = tx.Sql("select 1");
            Assert.Equal(1, await cmd.ExecuteScalarAsync([], CancellationToken.None));
        }

        await using (var next = await db.BeginWriteAsync(string.Empty, Guid.Empty))
        {
            Assert.Equal(string.Empty, next.TenantId);
            Assert.Equal(Guid.Empty, next.ActorId);
            var cmd = next.Sql("select 2");
            Assert.Equal(2, await cmd.ExecuteScalarAsync([], CancellationToken.None));
        }
    }
}
