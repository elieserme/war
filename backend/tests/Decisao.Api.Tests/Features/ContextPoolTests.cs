using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Api.Tests.Features;

/// <summary>The contexts are pooled: a context used by one request carries nothing into the next</summary>
[Collection("api")]
public sealed class ContextPoolTests(ApiFixture fixture)
{
    [Fact]
    public async Task ARentedContextHasTheTenantAndAuditOfItsScope()
    {
        AppDbContext first;
        AuditTrail firstAudit;
        await using (var scope = fixture.Api.Services.CreateAsyncScope())
        {
            first = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Set("11222333000181", Guid.NewGuid());
            firstAudit = first.Audit;
            first.Attach(new Color { Id = Guid.NewGuid(), Name = "x" });
            Assert.Equal("11222333000181", first.CurrentTenantId);
        }
        await using (var scope = fixture.Api.Services.CreateAsyncScope())
        {
            var second = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // The same context of the pool, with the state of the new scope
            Assert.Same(first, second);
            Assert.Equal("", second.CurrentTenantId);
            Assert.Same(scope.ServiceProvider.GetRequiredService<TenantContext>(), second.Tenant);
            Assert.Same(scope.ServiceProvider.GetRequiredService<AuditTrail>(), second.Audit);
            Assert.NotSame(firstAudit, second.Audit);
            Assert.Empty(second.ChangeTracker.Entries());
        }
    }
}
