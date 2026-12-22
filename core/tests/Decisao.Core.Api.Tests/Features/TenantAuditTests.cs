using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class TenantAuditTests(ApiFixture fixture)
{
    [Fact]
    public async Task AuditUsesTheAuthenticatedCompanyAndPreservesBothSnapshots()
    {
        var api = fixture.Api;
        var a = await api.SignUp("Loja A");
        var b = await api.SignUp("Loja B");
        var id = await api.Create(a, "/v1/colors", new { name = "red", rgb = "#f00", tenantId = b.CompanyId });
        (await api.Put("/v1/colors/" + id, new { name = "blue", rgb = "#00f" }, a)).Expect(204);
        (await api.Delete("/v1/colors/" + id, b)).Expect(404);
        Assert.Equal("RED/BLUE", await api.Scalar<string>("""
            select (old_values->>'name') || '/' || (new_values->>'name')
            from audit_logs where tenant_id = public.core_tenant($1) and entity_id = $2
              and action = 'update' and user_id is not null
            """, a.CompanyId, id));
        Assert.Equal(0L, await api.Scalar<long>(
            "select count(*) from audit_logs where tenant_id = public.core_tenant($1) and entity_id = $2", b.CompanyId, id));
    }
}
