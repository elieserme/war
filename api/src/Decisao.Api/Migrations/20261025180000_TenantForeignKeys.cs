using Decisao.Api.Core;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Migrations
{
    /// <summary>
    /// Puts tenant_id in every foreign key between company tables (TenantKeys), so a row can
    /// only point at a row of its own company. A database that already has a reference across
    /// companies fails here, and the row must be fixed first.
    /// </summary>
    [DbContext(typeof(AppDb))]
    [Migration("20261025180000_TenantForeignKeys")]
    public partial class TenantForeignKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(TenantKeys.Apply);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(TenantKeys.Revert);
        }
    }
}
