using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class SalesTests
{
    [Fact]
    public async Task RestoringLinesRequiresAllFourActiveReferences()
    {
        var owner = await Api.SignUp("Loja");
        var product = await Stocked(owner, "A", "10");
        await Api.Create(owner, "/v1/sales-orders", await Sale(owner, new { productId = product, quantity = "1" }));
        var db = Api.Services.GetRequiredService<DbSession>();
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await Api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await using var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Parse(owner.UserId()), scope: company, tenant: tenant);

        // This company has one row in each table. Roll the entire fixture back after the checks.
        async Task SetDeleted(string table, bool deleted)
        {
            var cmd = tx.Sql($"""
                update {table} set deleted_at = case when $2 then now() else null end
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
                  and (deleted_at is null) = $2
                """);
            Assert.Equal(1, await cmd.ExecuteAsync([owner.CompanyId, deleted], CancellationToken.None));
        }

        async Task RejectRestore(string table, string reference)
        {
            await tx.Transaction.SaveAsync("before_restore");
            var error = await Assert.ThrowsAsync<PostgresException>(() => SetDeleted(table, false));
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
            Assert.Equal("Inactive reference on " + reference, error.MessageText);
            await tx.Transaction.RollbackAsync("before_restore");
        }

        await SetDeleted("sales_order", true);
        await RejectRestore("sales_order_item", "sales_order_item.sales_order_id");
        await SetDeleted("stock_movement", true);
        await SetDeleted("stock_balance", true);
        await SetDeleted("product", true);
        await RejectRestore("sales_order", "sales_order_item.product_id");
        await RejectRestore("stock_movement", "stock_movement.product_id");
        await SetDeleted("product", false);
        await SetDeleted("warehouse", true);
        await RejectRestore("stock_movement", "stock_movement.warehouse_id");
        await SetDeleted("warehouse", false);
        await SetDeleted("stock_movement", false);
        await SetDeleted("stock_balance", false);
        await SetDeleted("sales_order", false);
        var active = tx.Sql("""
            select count(*) from sales_order_item
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and deleted_at is null
            """);
        Assert.Equal(1L, await active.ExecuteScalarAsync([owner.CompanyId], CancellationToken.None));
    }

    [Fact]
    public async Task MovementCannotUseSiblingCompanyWarehouse()
    {
        var owner = await Api.SignUp("Principal");
        await Stocked(owner, "A", "10");
        var sibling = Values.Cnpj();
        (await Api.Post("/v1/companies", new { cnpj = sibling, legalName = "Empresa", tradeName = "Filial" }, owner)).Expect(201);
        var warehouse = await Api.Scalar<Guid>("""
            select id from warehouse where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($2) and deleted_at is null and is_default
            """, owner.CompanyId, sibling);
        Assert.NotEqual(Guid.Empty, warehouse);
        var error = await Assert.ThrowsAsync<PostgresException>(() => Api.Exec("""
            update stock_movement set warehouse_id = $2
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and deleted_at is null
            """, owner.CompanyId, warehouse));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovementWaitsForProductDeletionAndRechecksTheResult(bool commit)
    {
        var owner = await Api.SignUp("Loja");
        await Stocked(owner, "A", "10");
        var unit = (await Api.Get("/v1/units?code=UN", owner)).Expect(200)[0].S("id");
        var target = Guid.Parse(await Api.Create(owner, "/v1/products", new
        {
            sku = "B", name = "Produto B", unitId = unit, salePrice = "10",
        }));
        var db = Api.Services.GetRequiredService<DbSession>();
        var actor = Guid.Parse(owner.UserId());
        var tenant = await Api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await Api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await using var deleting = await db.BeginWriteAsync(owner.CompanyId, actor, scope: company, tenant: tenant);
        await using var writing = await db.BeginWriteAsync(owner.CompanyId, actor, scope: company, tenant: tenant);
        var delete = deleting.Sql("""
            update product set deleted_at = now()
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)
              and id = $2 and deleted_at is null
            """);
        Assert.Equal(1, await delete.ExecuteAsync([owner.CompanyId, target], CancellationToken.None));
        var change = writing.Sql("""
            update stock_movement set product_id = $2
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and deleted_at is null
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = change.ExecuteAsync([owner.CompanyId, target], timeout.Token);
        var blocked = deleting.Sql("select pg_backend_pid() = any(pg_blocking_pids($1))");
        while (await blocked.ExecuteScalarAsync([writing.Connection.ProcessID], timeout.Token) is not true)
        {
            Assert.False(pending.IsCompleted);
            await Task.Delay(10, timeout.Token);
        }

        if (commit)
        {
            await deleting.CommitAsync();
            var error = await Assert.ThrowsAsync<PostgresException>(() => pending);
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
            Assert.Equal("Inactive reference on stock_movement.product_id", error.MessageText);
        }
        else
        {
            await deleting.Transaction.RollbackAsync();
            Assert.Equal(1, await pending);
        }
    }
}
