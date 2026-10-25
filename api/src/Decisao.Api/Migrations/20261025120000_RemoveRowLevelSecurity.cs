using Decisao.Api.Core;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Migrations
{
    /// <summary>
    /// Drops the row level security policies of TenantSecurity: the company rows are kept
    /// apart by the query filters of AppDb and the tenant_id conditions of the raw SQL
    /// </summary>
    [DbContext(typeof(AppDb))]
    [Migration("20261025120000_RemoveRowLevelSecurity")]
    public partial class RemoveRowLevelSecurity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantSecurity.TenantTables.Concat(TenantSecurity.NullableTenantTables))
            {
                migrationBuilder.Sql(Rls.Disable(table));
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantSecurity.TenantTables)
            {
                migrationBuilder.Sql(Rls.Enable(table));
            }
            foreach (var table in TenantSecurity.NullableTenantTables)
            {
                migrationBuilder.Sql(Rls.Enable(table, nullableTenant: true));
            }
        }
    }
}
