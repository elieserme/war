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
        // Other requests share the pool: any context rented is clean, and the used one comes back
        var reused = false;
        for (var i = 0; i < 100 && !reused; i++)
        {
            await using var scope = fixture.Api.Services.CreateAsyncScope();
            var next = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal("", next.CurrentTenantId);
            Assert.Same(scope.ServiceProvider.GetRequiredService<TenantContext>(), next.Tenant);
            Assert.Same(scope.ServiceProvider.GetRequiredService<AuditTrail>(), next.Audit);
            Assert.NotSame(firstAudit, next.Audit);
            Assert.Empty(next.ChangeTracker.Entries());
            reused = ReferenceEquals(first, next);
        }
        Assert.True(reused, "the context did not come back to the pool");
    }
}
