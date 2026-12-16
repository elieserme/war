using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Features;

/// <summary>The database of a scope: its own tenant, audit and connection, nothing kept after it</summary>
[Collection("api")]
public sealed class ScopeTests(ApiFixture fixture)
{
    [Fact]
    public async Task AScopeHasItsTenantAuditAndConnection()
    {
        AuditTrail firstAudit;
        await using (var scope = fixture.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDb>();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set("11222333000181", Guid.NewGuid());
            firstAudit = db.Audit;
            Assert.Equal("11222333000181", db.CurrentTenantId);
            Assert.Same(scope.ServiceProvider.GetRequiredService<Sql>(), db.Sql);
            // A transaction holds the connection; once it ends, the scope holds none
            await using (var tx = await db.Sql.Begin())
            {
                Assert.Equal(1, await db.Sql.Scalar<int>($"select 1"));
                Assert.NotNull(db.Sql.Transaction);
            }
            Assert.Null(db.Sql.Transaction);
        }
        await using (var scope = fixture.Api.Services.CreateAsyncScope())
        {
            var next = scope.ServiceProvider.GetRequiredService<AppDb>();
            Assert.Equal("", next.CurrentTenantId);
            Assert.Same(scope.ServiceProvider.GetRequiredService<TenantContext>(), next.Tenant);
            Assert.Same(scope.ServiceProvider.GetRequiredService<AuditTrail>(), next.Audit);
            Assert.NotSame(firstAudit, next.Audit);
        }
    }
}
