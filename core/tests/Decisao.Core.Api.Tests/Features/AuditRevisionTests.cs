using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class AuditRevisionTests(ApiFixture fixture)
{
    [Fact]
    public async Task FirstSnapshotAndLaterChangesShareOneRevisionAndKeepCreate()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var actor = Guid.Parse(owner.UserId());
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        var db = api.Services.GetRequiredService<DbSession>();
        await using var tx = await db.BeginWriteAsync(owner.CompanyId, actor);
        await tx.AuditAsync("TestEntity", first, AuditRevType.Create, """{"value":1}""", default);
        await tx.AuditAsync("TestEntity", second, AuditRevType.Delete, """{"value":2}""", default);
        await tx.AuditAsync("TestEntity", first, AuditRevType.Update, """{"value":3}""", default);
        await tx.CommitAsync();

        Assert.True(await api.Scalar<bool>("""
            select count(*) = 2 and count(distinct r.id) = 1
                and bool_and(r.user_id = $4 and r."timestamp" = $5)
                and bool_or(a.entity_id = $2 and a.rev_type = 0 and a.data = '{"value":3}'::jsonb)
                and bool_or(a.entity_id = $3 and a.rev_type = 2 and a.data = '{"value":2}'::jsonb)
            from audit_record a
            join audit_revision r on r.tenant_id = a.tenant_id and r.company_uuid = a.company_uuid and r.id = a.revision_id
            where a.tenant_id = public.core_tenant($1) and a.company_uuid = public.core_company($1)
              and a.entity_type = 'TestEntity' and a.entity_id in ($2, $3)
            """, owner.CompanyId, first, second, actor, tx.Now.ToUnixTimeMilliseconds()));
    }

    [Fact]
    public async Task DisabledAndRolledBackWritesLeaveNoRevision()
    {
        var api = fixture.Api;
        var owner = await api.SignUp("Loja");
        var db = api.Services.GetRequiredService<DbSession>();
        const string count = """
            select count(*) from audit_revision
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
            """;
        var initial = await api.Scalar<long>(count, owner.CompanyId);
        await using (var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Empty))
        {
            tx.Auditing = false;
            await tx.AuditAsync("TestEntity", Guid.CreateVersion7(), AuditRevType.Create, "{}", default);
            await tx.CommitAsync();
        }
        await using (var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Empty))
        {
            await tx.AuditAsync("TestEntity", Guid.CreateVersion7(), AuditRevType.Update, "{}", default);
            await using var command = tx.CreateCommand(count + " and user_id is null");
            command.Parameters.AddWithValue(owner.CompanyId);
            Assert.True((long)(await command.ExecuteScalarAsync())! > 0);
        }
        Assert.Equal(initial, await api.Scalar<long>(count, owner.CompanyId));
    }
}
