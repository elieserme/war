using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261221023116_MonthlyOutstandingBalance : Migration
{
    /// <inheritdoc />
    /// <remarks>Exposes unpaid monthly obligations to the billing access check.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION saas.oldest_unpaid_monthly() RETURNS timestamptz
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off
            AS $body$
                SELECT min(p.starts_at) FROM saas.monthly_period p
                WHERE p.tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid
                  AND NOT EXISTS (SELECT FROM saas.payment a
                      WHERE a.tenant_id=p.tenant_id AND a.company_id=p.company_id AND a.invoice_id=p.invoice_id)
            $body$;
            REVOKE ALL ON FUNCTION saas.oldest_unpaid_monthly() FROM PUBLIC;
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes the outstanding balance lookup used by billing restrictions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP FUNCTION saas.oldest_unpaid_monthly();");
    }
}
