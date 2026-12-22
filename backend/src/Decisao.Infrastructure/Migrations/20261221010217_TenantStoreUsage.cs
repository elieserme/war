using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221010217_TenantStoreUsage : Migration
{
    /// <inheritdoc />
    /// <remarks>Provides tenant-wide store usage for licensing decisions.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION saas.tenant_store_count() RETURNS bigint
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off
            AS $body$
                SELECT count(*) FROM organization.store
                WHERE tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid
            $body$;
            REVOKE ALL ON FUNCTION saas.tenant_store_count() FROM PUBLIC;
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes the tenant store usage function.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION saas.tenant_store_count();");
    }
}
